using System.Text.Json.Nodes;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Sheridan.Aspire.Pulumi;

public static class PulumiExtensions
{
    public static IResourceBuilder<PulumiStackResource> AddPulumiStack(
        this IDistributedApplicationBuilder builder,
        string name,
        string? stackName = null)
    {
        stackName = builder.Configuration[$"Pulumi:Stacks:{name}"]
            ?? builder.Configuration["Pulumi:Stack"]
            ?? stackName
            ?? builder.Environment.EnvironmentName.ToLowerInvariant();
        var resource = new PulumiStackResource(name, stackName);

        var esc = builder.Configuration["Pulumi:Esc"]?
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (esc is { Length: > 0 })
        {
            resource.EscEnvironments.AddRange(esc);
            resource.EscFromConfiguration = true;
        }

        // Before any step (or run-mode resource) resolves an output reference.
        builder.Eventing.Subscribe<BeforeStartEvent>((e, _) =>
        {
            PulumiStackBinding.BindToOnlyStack(e.Model);
            return Task.CompletedTask;
        });

        return builder.AddResource(resource)
            .ExcludeFromManifest()
            .HideInRunMode()
            .WithPipelineStepFactory(ctx => CreateSteps(resource))
            .WithPipelineConfiguration(context =>
            {
                PulumiStackBinding.BindToOnlyStack(context.Model); // resources added while the AppHost was starting
                PulumiReferenceOrdering.Configure(context, resource);
            });
    }

    /// <summary>
    /// Hides a deploy-only resource (one with no local counterpart) from the dashboard and <c>aspire describe</c> when running
    /// locally. The resource stays in the model, so <c>aspire publish</c> / <c>aspire deploy</c> are unaffected.
    /// </summary>
    public static IResourceBuilder<T> HideInRunMode<T>(this IResourceBuilder<T> builder) where T : IResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!builder.ApplicationBuilder.ExecutionContext.IsRunMode) return builder;
        return builder.WithInitialState(new CustomResourceSnapshot
        {
            ResourceType = builder.Resource.GetType().Name,
            Properties = [],
            IsHidden = true,
        });
    }

    public static IResourceBuilder<PulumiStackResource> WithOrganization(
        this IResourceBuilder<PulumiStackResource> builder, string organization)
    {
        builder.Resource.Organization = organization;
        return builder;
    }

    /// <summary>Sets the Pulumi project name, overriding the Aspire resource name. Lets several stacks (each with a distinct stack name) share one Pulumi project.</summary>
    public static IResourceBuilder<PulumiStackResource> WithProjectName(
        this IResourceBuilder<PulumiStackResource> builder, string projectName)
    {
        builder.Resource.ProjectNameOverride = projectName;
        return builder;
    }

    /// <summary>
    /// Adds a short hash of <paramref name="seed"/> (a company or user name, say) to the names of the Azure resources whose
    /// names are shared by all of Azure, such as storage accounts and container registries, so that they don't collide with
    /// someone else's. The names stay the same on every run. Adding or changing it on a deployed stack renames, and so
    /// replaces, those resources.
    /// </summary>
    public static IResourceBuilder<PulumiStackResource> WithUniqueNames(
        this IResourceBuilder<PulumiStackResource> builder, string seed)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(seed);
        builder.Resource.UniqueNameSeed = seed.Trim().ToLowerInvariant(); // as names are: a change of case renames nothing
        return builder;
    }

    public static IResourceBuilder<PulumiStackResource> WithEscEnvironment(
        this IResourceBuilder<PulumiStackResource> builder, params string[] environments)
    {
        if (!builder.Resource.EscFromConfiguration)
            builder.Resource.EscEnvironments.AddRange(environments);
        return builder;
    }

    /// <summary>
    /// Uses a self-managed Pulumi backend instead of Pulumi Cloud: <c>aspire deploy</c>/<c>destroy</c> skip <c>pulumi whoami</c> and ESC,
    /// create the stack with <c>pulumi stack init</c>, and run every <c>pulumi</c> command with PULUMI_BACKEND_URL set.
    /// <paramref name="pathOrUrl"/> is a directory or a backend URL (<c>file://...</c>, <c>s3://...</c>); it defaults to <c>file://~</c>.
    /// Without this call a local backend is still detected from PULUMI_BACKEND_URL or <c>pulumi login file://...</c>.
    /// Passphrase-encrypted stacks read PULUMI_CONFIG_PASSPHRASE (or PULUMI_CONFIG_PASSPHRASE_FILE) from the environment.
    /// </summary>
    public static IResourceBuilder<PulumiStackResource> WithLocalBackend(
        this IResourceBuilder<PulumiStackResource> builder, string? pathOrUrl = null)
    {
        builder.Resource.LocalBackendUrl = PulumiBackend.ToFileUrl(pathOrUrl ?? "~");
        return builder;
    }

    /// <summary>
    /// Sets the version of a provider plugin (such as <c>azure-native</c>) written into the generated program, in place of
    /// the tested one. Null writes none, so Pulumi uses an installed plugin or the newest release.
    /// </summary>
    public static IResourceBuilder<PulumiStackResource> WithProviderVersion(
        this IResourceBuilder<PulumiStackResource> builder, string provider, string? version)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(provider);
        if (version is not null) ArgumentException.ThrowIfNullOrEmpty(version);
        builder.Resource.ProviderVersions[provider] = version;
        return builder;
    }

    /// <summary>
    /// Adds stack config (<c>pulumi config set</c>) for <c>Pulumi.&lt;stack&gt;.yaml</c>, e.g. <c>WithConfig("azure-native:metadataHost", "localhost:4577")</c>. Works with or without ESC.
    /// With <paramref name="secret"/> the value is never written to the generated file: the pipeline runs <c>pulumi config set --secret</c>
    /// (value on stdin) so Pulumi stores it encrypted with the stack's secrets provider.
    /// </summary>
    public static IResourceBuilder<PulumiStackResource> WithConfig(
        this IResourceBuilder<PulumiStackResource> builder, string key, string value, bool secret)
    {
        ArgumentNullException.ThrowIfNull(value);
        var resource = builder.Resource;
        if (secret)
        {
            resource.StackConfig.Remove(key);
            resource.StackSecretConfig[key] = value;
        }
        else
        {
            resource.StackSecretConfig.Remove(key);
            resource.StackConfig[key] = value;
        }
        return builder;
    }

    /// <summary>Adds plain stack config; see <see cref="WithConfig(IResourceBuilder{PulumiStackResource}, string, string, bool)"/>.</summary>
    public static IResourceBuilder<PulumiStackResource> WithConfig(
        this IResourceBuilder<PulumiStackResource> builder, string key, string value) =>
        builder.WithConfig(key, value, secret: false);

    /// <summary>Shorthand for <c>WithConfig</c> that prefixes the key with the provider namespace: <c>WithProviderConfig("azure-native", "metadataHost", "localhost:4577")</c> sets <c>azure-native:metadataHost</c>.</summary>
    public static IResourceBuilder<PulumiStackResource> WithProviderConfig(
        this IResourceBuilder<PulumiStackResource> builder, string provider, string key, string value, bool secret = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return builder.WithConfig($"{provider}:{key}", value, secret);
    }

    /// <summary>
    /// Deploys <paramref name="dependency"/> to completion before this stack's infrastructure is provisioned, and destroys
    /// this stack before it on <c>aspire destroy</c>. Only orders the two stacks' provision, deploy and destroy steps. This is implied automatically whenever a resource in this
    /// stack references (WithReference/WaitFor/<see cref="PulumiOutputReference"/>) a resource in <paramref name="dependency"/>;
    /// call it explicitly for dependencies Aspire can't see. This stack's program is regenerated after its own provision
    /// pass (i.e. after <paramref name="dependency"/> has deployed), so values read from the dependency's outputs resolve
    /// on the first deploy.
    /// </summary>
    public static IResourceBuilder<PulumiStackResource> DependsOnStack(
        this IResourceBuilder<PulumiStackResource> builder, IResourceBuilder<PulumiStackResource> dependency)
    {
        var dependencyResource = dependency.Resource;
        builder.WithAnnotation(new PulumiStackDependencyAnnotation(dependencyResource));
        return builder.WithPipelineConfiguration(context =>
        {
            var dependencyDeploy = context.GetSteps(dependencyResource, WellKnownPipelineTags.DeployCompute);
            var provision = context.GetSteps(builder.Resource, WellKnownPipelineTags.ProvisionInfrastructure);
            provision.DependsOn(dependencyDeploy);
            PulumiReferenceOrdering.OrderDestroy(context, builder.Resource, dependencyResource);
        });
    }

    private static IEnumerable<PipelineStep> CreateSteps(PulumiStackResource resource)
    {
        var publish = new PipelineStep
        {
            Name = $"pulumi-publish-{resource.Name}",
            Description = $"Generate the Pulumi project for '{resource.Name}'",
            Resource = resource,
            Action = ctx => WriteProjectAsync(ctx, resource),
        };
        publish.RequiredBy(WellKnownPipelineSteps.Publish);
        publish.DependsOn(WellKnownPipelineSteps.PublishPrereq);

        var provision = new PipelineStep
        {
            Name = $"pulumi-provision-{resource.Name}",
            Description = $"Check the login (Pulumi Cloud) or use the local backend, ensure the ESC environment (Cloud only) and stack exist, and create the infrastructure images are pushed to for '{resource.Name}'",
            Resource = resource,
            Tags = [WellKnownPipelineTags.ProvisionInfrastructure],
            Action = ctx => ProvisionAsync(ctx, resource),
        };
        provision.DependsOn(publish);
        provision.DependsOn(WellKnownPipelineSteps.DeployPrereq);

        var deploy = new PipelineStep
        {
            Name = $"pulumi-deploy-{resource.Name}",
            Description = $"Run 'pulumi up' for '{resource.Name}'",
            Resource = resource,
            Tags = [WellKnownPipelineTags.DeployCompute],
            Action = ctx => DeployAsync(ctx, resource),
        };
        deploy.DependsOn(provision);
        deploy.RequiredBy(WellKnownPipelineSteps.Deploy);

        var destroy = new PipelineStep
        {
            Name = $"pulumi-destroy-{resource.Name}",
            Description = $"Run 'pulumi destroy' for '{resource.Name}'",
            Resource = resource,
            Action = ctx => DestroyAsync(ctx, resource),
        };
        destroy.DependsOn(publish);
        destroy.DependsOn(WellKnownPipelineSteps.DestroyPrereq);
        destroy.RequiredBy(WellKnownPipelineSteps.Destroy);

        return [publish, PulumiPreview.CreateStep(resource, publish), provision, deploy, destroy];
    }

    private static readonly SemaphoreSlim Contributing = new(1, 1);

    internal static string ProjectDirectory(PipelineStepContext ctx, PulumiStackResource resource) =>
        Path.Combine(ctx.Services.GetRequiredService<IPipelineOutputService>().GetOutputDirectory(resource), "pulumi");

    internal static async Task WriteProjectAsync(PipelineStepContext ctx, PulumiStackResource resource)
    {
        PulumiStackBinding.EnsureUnique(ctx.Model, resource);

        var dir = ProjectDirectory(ctx, resource);
        Directory.CreateDirectory(dir);

        // Set before contributing: contributors resolve stack outputs (PulumiOutputReference) from this directory.
        resource.ProjectDirectory = dir;

        using var secrets = PulumiSecretScope.Begin();
        PulumiProgram program;
        var (linked, deployedBefore) = PulumiReferenceOrdering.LinkedStacks(ctx.Model, ctx.ExecutionContext, resource);
        // Contributors keep what they last made on their resources, and those of a linked stack are run here too, so one
        // program at a time, this stack's own contributors last.
        await Contributing.WaitAsync(ctx.CancellationToken);
        try
        {
            var others = new List<(PulumiStackResource, PulumiProgram)>();
            foreach (var other in linked)
            {
                other.ProjectDirectory ??= ProjectDirectory(ctx, other); // its contributors may read its outputs
                try
                {
                    others.Add((other, await ContributeAsync(ctx, other)));
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    throw new InvalidOperationException(
                        $"The program of stack '{resource.Name}' needs that of stack '{other.Name}', which could not be made: {e.Message}", e);
                }
            }
            program = await ContributeAsync(ctx, resource);
            if (others.Count > 0) PulumiCrossStack.Apply(program, resource, others, deployedBefore);
        }
        finally
        {
            Contributing.Release();
        }

        resource.HasApps = program.HasApps;
        resource.Program = program;
        ThrowIfOtherStackIsRead(program, ctx.Model, resource);
        resource.InfraTargets.Clear();
        resource.InfraTargets.AddRange(program.GetInfrastructureTargets());

        foreach (var (provider, version) in resource.ProviderVersions)
        {
            if (version is null) program.ProviderVersions.Remove(provider);
            else program.ProviderVersions[provider] = version;
        }

        var description = $"Generated by Aspire for '{resource.Name}'";
        resource.ProgramDescription = description;
        var yaml = program.ToYaml(resource.ProjectName, description);
        if (secrets.IsWrittenTo(yaml))
            throw new InvalidOperationException(
                $"The program of '{resource.Name}' would hold the value of a secret stack output as plain text, so it was not written. " +
                "Pass secret values with PulumiProgram.AddSecretValue (environment variables of compute resources already are).");
        await File.WriteAllTextAsync(Path.Combine(dir, "Pulumi.yaml"), yaml, ctx.CancellationToken);

        var stackFile = Path.Combine(dir, $"Pulumi.{resource.StackName}.yaml");
        await File.WriteAllTextAsync(stackFile,
            PulumiBackend.RenderStackFile(resource.UsesLocalBackend ? null : resource.StackEscReferences, resource.StackConfig,
                File.Exists(stackFile) ? await File.ReadAllTextAsync(stackFile, ctx.CancellationToken) : null),
            ctx.CancellationToken);

        ctx.Logger.LogInformation("Wrote Pulumi project to {Directory}", dir);
    }

    /// <summary>The program that the resources bound to a stack make, before anything is taken from other stacks.</summary>
    private static async Task<PulumiProgram> ContributeAsync(PipelineStepContext ctx, PulumiStackResource resource)
    {
        var program = new PulumiProgram();
        await program.LoadSecretParametersAsync(ctx.Model, ctx.CancellationToken);
        foreach (var c in ctx.Model.Resources.OfType<IPulumiProgramContributor>().Where(c => c.Stack is null || c.Stack == resource))
        {
            using var _ = program.BeginResource(c);
            await c.ContributeAsync(program, ctx);
        }
        program.Complete();
        // After every contributor, since the output a reference names may be declared by a later one; before the
        // infrastructure targets are computed, which follow the "${...}" references.
        program.ResolveOutputReferences(resource);
        program.ApplyOrderings();
        return program;
    }

    // A program can only read what it declares. A name it lacks that is made from a resource of another stack (such as the
    // identity of a compute environment there) would be written without complaint and fail 'pulumi up'.
    private static void ThrowIfOtherStackIsRead(PulumiProgram program, DistributedApplicationModel model, PulumiStackResource resource)
    {
        // Apps too: they are hosted in the stack of their compute environment.
        var stacks = model.Resources.OfType<PulumiStackResource>().ToList();
        var elsewhere = model.Resources
            .Select(r => (Resource: r, Stack: PulumiReferenceOrdering.HostStack(r, stacks)))
            .Where(c => c.Stack is not null && c.Stack != resource)
            .Select(c => (Id: new string([.. c.Resource.Name.Where(char.IsAsciiLetterOrDigit)]), c.Resource, c.Stack))
            .OrderByDescending(c => c.Id.Length)
            .ToList();
        var problems = (from reference in program.UndeclaredReferences()
                        let owner = elsewhere.FirstOrDefault(c => reference.Name.StartsWith(c.Id, StringComparison.OrdinalIgnoreCase))
                        where owner.Resource is not null && !resource.StackConfig.ContainsKey(reference.Name)
                        select $"'{reference.Holder}' reads '{reference.Name}' of '{owner.Resource.Name}', which is in stack '{owner.Stack!.Name}'").ToList();
        if (problems.Count == 0) return;
        throw new InvalidOperationException(
            $"The program of stack '{resource.Name}' reads resources of other Pulumi stacks, which 'pulumi up' cannot resolve. " +
            "Put them in the same stack (for example a data resource and the compute environment of the apps that use it, " +
            "or a virtual network and the environment in its subnet):" + string.Concat(problems.Distinct().Select(p => $"{Environment.NewLine}- {p}")));
    }

    // Secret config lives encrypted in Pulumi.<stack>.yaml, which is regenerated on every write, so it is (re)applied
    // after each regeneration, together with the secret values the program declares (PulumiProgram.AddSecretValue).
    // Values go over stdin, never on the command line or into the generated file.
    internal static async Task ApplySecretConfigAsync(string dir, PulumiStackResource resource, ILogger log, CancellationToken ct)
    {
        await PulumiSecretsProvider.RestoreAsync(dir, resource, log, ct);
        foreach (var (key, value) in resource.StackSecretConfig.Concat(resource.Program?.SecretValues ?? new Dictionary<string, string>()))
            await PulumiCli.RunOrThrowAsync(dir, ["config", "set", "--secret", "--non-interactive", "--stack", resource.QualifiedStack, "--", key],
                log, ct, stdin: value + "\n", env: resource.CliEnvironment); // pulumi drops one trailing newline
    }

    /// <summary>The <c>type::name</c> keys of the resources in the stack's state (empty for a new stack).</summary>
    internal static async Task<string> StateExportAsync(string dir, PulumiStackResource resource, CancellationToken ct) =>
        await PulumiCli.CaptureAsync(dir, ["stack", "export", "--stack", resource.QualifiedStack], ct, resource.CliEnvironment);

    /// <summary>
    /// The URNs of the resources in the stack's state that the program no longer declares (removed or renamed in the model).
    /// Pulumi plans them for deletion, and refuses a targeted update that would delete a resource it does not target.
    /// The stack itself and provider resources are not candidates (Pulumi manages them).
    /// </summary>
    internal static List<string> ParseStaleUrns(string stackExportJson, Func<string, bool> inProgram)
    {
        var stale = new List<string>();
        if (string.IsNullOrWhiteSpace(stackExportJson)) return stale;
        var staleSet = new HashSet<string>();
        using var doc = System.Text.Json.JsonDocument.Parse(stackExportJson);
        if (doc.RootElement.TryGetProperty("deployment", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.Object
            && d.TryGetProperty("resources", out var rs) && rs.ValueKind == System.Text.Json.JsonValueKind.Array)
            // State lists parents before their children.
            foreach (var r in rs.EnumerateArray())
                if (r.TryGetProperty("urn", out var u) && u.GetString() is { } urn)
                {
                    var parts = urn.Split("::", 4);
                    if (parts.Length != 4) continue;
                    var type = parts[2][(parts[2].LastIndexOf('$') + 1)..];
                    if (type == "pulumi:pulumi:Stack" || type.StartsWith("pulumi:providers:")) continue;
                    var parent = r.TryGetProperty("parent", out var pp) ? pp.GetString() : null;
                    var topLevel = parent is null || parent.Contains("::pulumi:pulumi:Stack::");
                    // A child of a component (e.g. a ConfigGroup's workloads) is only stale together with its parent.
                    var isStale = topLevel ? !inProgram($"{type}::{parts[3]}") : staleSet.Contains(parent!);
                    if (!isStale || !staleSet.Add(urn)) continue;
                    stale.Add(urn);
                }
        return stale;
    }

    /// <summary>The inputs of the resources in a stack export, by the <c>type::name</c> keys of <see cref="ParseStateResources"/>.</summary>
    internal static Dictionary<string, System.Text.Json.Nodes.JsonObject> ParseStateInputs(string stackExportJson)
    {
        var inputs = new Dictionary<string, System.Text.Json.Nodes.JsonObject>();
        if (string.IsNullOrWhiteSpace(stackExportJson)) return inputs;
        if (System.Text.Json.Nodes.JsonNode.Parse(stackExportJson)?["deployment"]?["resources"] is System.Text.Json.Nodes.JsonArray resources)
            foreach (var r in resources)
                // Not the entry a replacement has yet to delete: it shares the URN and holds what the resource was before.
                if (r?["delete"]?.GetValue<bool>() != true && r?["urn"]?.GetValue<string>().Split("::", 4) is { Length: 4 } parts && r["inputs"] is System.Text.Json.Nodes.JsonObject value)
                    inputs[$"{parts[2][(parts[2].LastIndexOf('$') + 1)..]}::{parts[3]}"] = value;
        return inputs;
    }

    /// <summary>
    /// The resources that a failed replacement has deleted and not yet recreated, and those whose creation or update did not
    /// finish (Pulumi retries them as soon as they are targeted).
    /// </summary>
    internal static HashSet<string> ParseUnfinishedResources(string stackExportJson)
    {
        var unfinished = new HashSet<string>();
        if (string.IsNullOrWhiteSpace(stackExportJson)) return unfinished;
        if (JsonNode.Parse(stackExportJson)?["deployment"]?["resources"] is JsonArray resources)
            foreach (var r in resources)
                if ((r?["pendingReplacement"]?.GetValue<bool>() == true || r?["initErrors"] is JsonArray { Count: > 0 })
                    && r["urn"]?.GetValue<string>().Split("::", 4) is { Length: 4 } parts)
                    unfinished.Add($"{parts[2][(parts[2].LastIndexOf('$') + 1)..]}::{parts[3]}");
        return unfinished;
    }

    /// <summary>The resources that have an old copy which a replacement has yet to delete.</summary>
    internal static HashSet<string> ParseUndeletedResources(string stackExportJson)
    {
        var undeleted = new HashSet<string>();
        if (string.IsNullOrWhiteSpace(stackExportJson)) return undeleted;
        if (JsonNode.Parse(stackExportJson)?["deployment"]?["resources"] is JsonArray resources)
            foreach (var r in resources)
                if (r?["delete"]?.GetValue<bool>() == true && r["urn"]?.GetValue<string>().Split("::", 4) is { Length: 4 } parts)
                    undeleted.Add($"{parts[2][(parts[2].LastIndexOf('$') + 1)..]}::{parts[3]}");
        return undeleted;
    }

    /// <summary>What each resource in a stack export depends on, both by the <c>type::name</c> keys of <see cref="ParseStateResources"/>.</summary>
    internal static Dictionary<string, HashSet<string>> ParseStateDependencies(string stackExportJson)
    {
        var dependencies = new Dictionary<string, HashSet<string>>();
        if (string.IsNullOrWhiteSpace(stackExportJson)) return dependencies;
        static string? Key(JsonNode? urn) => urn?.GetValue<string>().Split("::", 4) is { Length: 4 } parts
            ? $"{parts[2][(parts[2].LastIndexOf('$') + 1)..]}::{parts[3]}" : null;
        if (JsonNode.Parse(stackExportJson)?["deployment"]?["resources"] is JsonArray resources)
            foreach (var r in resources)
            {
                if (r?["delete"]?.GetValue<bool>() == true || Key(r?["urn"]) is not { } key) continue;
                var urns = new List<JsonNode?> { r!["deletedWith"] };
                urns.AddRange(r["dependencies"] as JsonArray ?? []);
                urns.AddRange(r["replaceWith"] as JsonArray ?? []);
                foreach (var property in r["propertyDependencies"] as JsonObject ?? [])
                    urns.AddRange(property.Value as JsonArray ?? []);
                dependencies[key] = urns.Select(Key).OfType<string>().ToHashSet();
            }
        return dependencies;
    }

    /// <summary>The URN of each resource of a stack export by its <c>type::name</c> key; it differs from those two for a resource with a parent.</summary>
    internal static Dictionary<string, string> ParseStateUrns(string stackExportJson)
    {
        var urns = new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(stackExportJson)) return urns;
        if (JsonNode.Parse(stackExportJson)?["deployment"]?["resources"] is JsonArray resources)
            foreach (var r in resources)
                if (r?["urn"]?.GetValue<string>() is { } urn && urn.Split("::", 4) is { Length: 4 } parts)
                    urns[$"{parts[2][(parts[2].LastIndexOf('$') + 1)..]}::{parts[3]}"] = urn;
        return urns;
    }

    /// <summary>The <c>pulumi state rename</c> calls for the program's aliases: the URN as the state has it (with any parent type) and the new name.</summary>
    internal static List<(string Urn, string NewName)> StateRenames(PulumiProgram program, string stackExportJson)
    {
        var urns = ParseStateUrns(stackExportJson);
        return program.PendingRenames(ParseStateResources(stackExportJson))
            .Select(r => (urns[$"{r.Type}::{r.OldName}"], r.NewName)).ToList();
    }

    internal static HashSet<string> ParseStateResources(string stackExportJson)
    {
        var keys = new HashSet<string>();
        if (string.IsNullOrWhiteSpace(stackExportJson)) return keys;
        using var doc = System.Text.Json.JsonDocument.Parse(stackExportJson);
        if (doc.RootElement.TryGetProperty("deployment", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.Object
            && d.TryGetProperty("resources", out var rs) && rs.ValueKind == System.Text.Json.JsonValueKind.Array)
            foreach (var r in rs.EnumerateArray())
                if (r.TryGetProperty("urn", out var u) && u.GetString() is { } urn)
                {
                    // urn:pulumi:<stack>::<project>::<[parent$]type>::<name>
                    var parts = urn.Split("::", 4);
                    if (parts.Length == 4) keys.Add($"{parts[2][(parts[2].LastIndexOf('$') + 1)..]}::{parts[3]}");
                }
        return keys;
    }

    private static async Task ProvisionAsync(PipelineStepContext ctx, PulumiStackResource resource)
    {
        var dir = ProjectDirectory(ctx, resource);
        var ct = ctx.CancellationToken;
        var log = ctx.Logger;

        var local = resource.UsesLocalBackend;

        if (local)
        {
            PulumiBackend.EnsureFileBackendDirectory(resource.BackendUrl);
            log.LogInformation("Using self-managed Pulumi backend {Backend}; skipping 'pulumi whoami' and ESC.", resource.BackendUrl);
            if (MissesPassphrase(resource))
                log.LogWarning("PULUMI_CONFIG_PASSPHRASE is not set; the non-interactive pulumi calls will fail on a passphrase-encrypted stack (set it to an empty string for none).");
        }
        else if (await PulumiCli.RunAsync(dir, ["whoami"], log, ct, env: resource.CliEnvironment) != 0)
            throw new InvalidOperationException("Not logged in to a Pulumi backend. Run 'pulumi login' (or set PULUMI_ACCESS_TOKEN) and retry.");

        if (!local && resource.UsesDefaultEscEnvironment
            && !await PulumiCli.EnvironmentExistsAsync(dir, resource.QualifiedDefaultEscEnvironment, log, ct, env: resource.CliEnvironment))
        {
            log.LogInformation("Creating ESC environment {Environment}", resource.QualifiedDefaultEscEnvironment);
            await PulumiCli.RunOrThrowAsync(dir, ["env", "init", resource.QualifiedDefaultEscEnvironment, "--file", "-"], log, ct,
                stdin: "values:\n  pulumiConfig: {}\n", env: resource.CliEnvironment);
        }

        if (local && resource.EscEnvironments.Count > 0)
            log.LogWarning("ESC environments are ignored with a self-managed backend: {Environments}", string.Join(", ", resource.EscEnvironments));
        // --create also initialises a missing stack on self-managed backends.
        await PulumiCli.RunOrThrowAsync(dir, ["stack", "select", resource.QualifiedStack, "--create", .. PulumiSecretsProvider.CreateArgs(resource)], log, ct, env: resource.CliEnvironment);
        await ApplySecretConfigAsync(dir, resource, log, ct);
        await ForgetSupersededAsync(dir, resource, log, ct);

        if (!resource.HasApps)
        {
            resource.InfrastructureProvisioned = true;
            return;
        }

        // Provision pass: create all infrastructure (everything but the apps) so that images can be pushed (the registry
        // exists) and so that every stack output the apps consume exists when the deploy pass regenerates the program.
        var args = new List<string> { "up", "--yes", "--skip-preview", "--non-interactive" };
        foreach (var (type, name) in resource.InfraTargets)
            args.AddRange(["--target", $"urn:pulumi:{resource.StackName}::{resource.ProjectName}::{type}::{name}"]);
        if (resource.InfraTargets.Count > 0)
        {
            // Infrastructure that depends on an app (e.g. an API Management backend on a container app's ingress FQDN) is
            // not only untargeted but, on a first deploy, left out of the program for this pass: Pulumi YAML evaluates
            // untargeted resources too, and on older CLI versions a nested property of an app that does not exist yet is
            // nil, which fails the update. The deploy pass creates it with the full program.
            //
            // On a redeploy that infrastructure is already in state. A resource missing from the program but in state is
            // planned for deletion, which Pulumi refuses unless it is targeted. When the apps are in state too the full
            // program evaluates fine, so it is used and the app-dependent resources are targeted (no churn). What reads an
            // app that is not in state yet is kept with its changes ignored, and the deploy pass updates it.
            //
            // Resources removed from (or renamed in) the model are in state but not in the program: Pulumi plans them for
            // deletion and refuses the targeted update unless they are targeted too, so they are added to the targets. Not the
            // workloads, which something running may still call: they are written into this pass's program instead.
            var stateJson = await StateExportAsync(dir, resource, ct);
            var program = resource.Program!;
            // An alias is not enough in a targeted update: when an app in state depends on the renamed resource and is not
            // targeted, Pulumi writes the resource to the state twice and every later update fails. Rename it up front.
            var renames = StateRenames(program, stateJson);
            foreach (var (urn, newName) in renames)
                await PulumiCli.RunOrThrowAsync(dir,
                    ["state", "rename", urn, newName, "--stack", resource.QualifiedStack, "--yes", "--non-interactive"],
                    log, ct, env: resource.CliEnvironment);
            if (renames.Count > 0) stateJson = await StateExportAsync(dir, resource, ct);
            var urns = ParseStateUrns(stateJson);
            string Urn(string type, string name) =>
                urns.GetValueOrDefault($"{type}::{name}") ?? $"urn:pulumi:{resource.StackName}::{resource.ProjectName}::{type}::{name}";
            var state = ParseStateResources(stateJson);
            // Removed workloads stay until the deploy pass, which updates what reads them first.
            var removed = program.RemovedWorkloads(stateJson);
            ProvisionPlan Plan(IReadOnlyCollection<(string Type, string Name, string Urn)> moving) => program.PlanProvision(
                resource.ProjectName, resource.ProgramDescription, state, moving, ParseStateInputs(stateJson),
                ParseUnfinishedResources(stateJson), ParseStateDependencies(stateJson), ParseUndeletedResources(stateJson), removed);
            var stale = ParseStaleUrns(stateJson, key => program.DeclaresResource(key)
                || removed.Any(r => key == $"{((IDictionary<string, object?>)r.Value!)["type"]}::{r.Key}"));
            // What is targeted anyway doesn't need to be moved on its own.
            var targeted = args.Concat(Plan([]).ExtraTargets.Select(t => Urn(t.Type, t.Name))).Concat(stale).ToHashSet();
            var moving = PulumiProviderVersions.OnOtherProviders(stateJson, program.ProviderVersions, targeted);
            var plan = Plan(moving);
            foreach (var (type, name) in plan.ExtraTargets)
                args.AddRange(["--target", Urn(type, name)]);
            foreach (var urn in stale)
                args.AddRange(["--target", urn]);
            // By the URN in the state, which also covers a resource with a parent.
            foreach (var (type, name, urn) in moving)
                if (program.DeclaresResource($"{type}::{name}"))
                    args.AddRange(["--target", urn]);

            var programFile = Path.Combine(dir, "Pulumi.yaml");
            var fullProgram = plan.ProvisionYaml is null ? null : await File.ReadAllTextAsync(programFile, ct);
            try
            {
                if (fullProgram is not null) await File.WriteAllTextAsync(programFile, plan.ProvisionYaml!, ct);
                await UpAsync(dir, args, resource, log, ct);
            }
            finally
            {
                if (fullProgram is not null) await File.WriteAllTextAsync(programFile, fullProgram, CancellationToken.None);
            }
        }
        resource.InfrastructureProvisioned = true;
    }

    /// <summary>Whether a self-managed stack may need a passphrase that isn't set.</summary>
    internal static bool MissesPassphrase(PulumiStackResource resource) =>
        !PulumiSecretsProvider.UsesKeyService(resource)
        && Environment.GetEnvironmentVariable("PULUMI_CONFIG_PASSPHRASE") is null
        && Environment.GetEnvironmentVariable("PULUMI_CONFIG_PASSPHRASE_FILE") is null;

    // Drops from the state, without deleting anything in Azure, what another resource of the program has taken over.
    private static async Task ForgetSupersededAsync(string dir, PulumiStackResource resource, ILogger log, CancellationToken ct)
    {
        if (resource.Program is not { Superseded.Count: > 0 } program) return;
        var urns = ParseStateUrns(await StateExportAsync(dir, resource, ct));
        foreach (var (type, name) in program.Superseded)
            if (urns.TryGetValue($"{type}::{name}", out var urn))
                await PulumiCli.RunOrThrowAsync(dir, ["state", "delete", urn, "--stack", resource.QualifiedStack, "--yes", "--non-interactive"],
                    log, ct, env: resource.CliEnvironment);
    }

    private static async Task DeployAsync(PipelineStepContext ctx, PulumiStackResource resource)
    {
        // The provision pass has created all the infrastructure (and any stack this one depends on has been deployed), so
        // values read from stack outputs (e.g. a new storage account's endpoint) that were unavailable when the program was
        // first generated resolve now.
        if (resource.HasApps) await WriteProjectAsync(ctx, resource);
        await ApplySecretConfigAsync(ProjectDirectory(ctx, resource), resource, ctx.Logger, ctx.CancellationToken);
        await UpAsync(ProjectDirectory(ctx, resource), ["up", "--yes", "--skip-preview", "--non-interactive"], resource, ctx.Logger, ctx.CancellationToken);
    }

    private static Task UpAsync(string dir, IReadOnlyList<string> args, PulumiStackResource resource, ILogger log, CancellationToken ct) =>
        PulumiCli.RetryUpAsync(
            onLine => PulumiCli.RunOrThrowAsync(dir, args, log, ct, env: resource.CliEnvironment, onLine: onLine),
            resource.Program?.TransientErrors ?? [], log, ct);

    private static async Task DestroyAsync(PipelineStepContext ctx, PulumiStackResource resource)
    {
        var dir = ProjectDirectory(ctx, resource);
        // Without its directory, a local backend that was never used fails to open instead of reporting a missing stack.
        if (resource.UsesLocalBackend) PulumiBackend.EnsureFileBackendDirectory(resource.BackendUrl);
        // A stack that was never created has nothing to destroy. Failing would keep the stacks it depends on from being destroyed.
        if (!await PulumiCli.TrySelectStackAsync(dir, resource.QualifiedStack, ctx.Logger, ctx.CancellationToken, resource.CliEnvironment))
        {
            await ctx.ReportingStep.CompleteAsync(
                $"The backend has no stack '{resource.QualifiedStack}', so there is nothing to destroy. If it was deployed, check which backend pulumi is logged in to.",
                CompletionState.CompletedWithWarning, ctx.CancellationToken);
            return;
        }
        await ApplySecretConfigAsync(dir, resource, ctx.Logger, ctx.CancellationToken);
        await PulumiCli.RetryDestroyAsync(
            onLine => PulumiCli.RunOrThrowAsync(dir, ["destroy", "--yes", "--non-interactive"], ctx.Logger, ctx.CancellationToken,
                env: resource.CliEnvironment, onLine: onLine),
            ctx.Logger, ctx.CancellationToken);
    }
}
