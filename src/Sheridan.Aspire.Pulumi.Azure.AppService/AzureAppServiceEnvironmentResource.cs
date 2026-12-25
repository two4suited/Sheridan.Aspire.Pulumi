using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure;
using Microsoft.Extensions.Logging;

namespace Sheridan.Aspire.Pulumi.Azure.AppService;

/// <summary>
/// An Azure App Service environment provisioned by Pulumi (azure-native). Pulumi counterpart of the official
/// <c>AzureAppServiceEnvironmentResource</c>: resource group, Linux App Service plan, container registry, pull identity
/// (AcrPull) and a "website contributor" identity (Reader), optionally the Aspire dashboard site and Application Insights
/// (backed by a Log Analytics workspace). Compute resources targeting it are built, pushed to the registry and deployed as
/// Linux container web apps.
/// </summary>
public sealed class AzureAppServiceEnvironmentResource : PulumiAzureResource, IComputeEnvironmentResource, IContainerRegistry, IPulumiManagedIdentityResource, IPulumiPublicEndpointEnvironment
{
    private const string AcrLoginTag = "acr-login";
    internal const string ContributorRoleSuffix = "Reader";

    public AzureAppServiceEnvironmentResource(string name) : base(name)
    {
        Annotations.Add(new PipelineStepAnnotation(_ => (IEnumerable<PipelineStep>)
        [
            new PipelineStep
            {
                Name = $"pulumi-prepare-{name}",
                Description = $"Targets compute resources at the App Service environment '{name}'",
                Action = PrepareDeploymentTargetsAsync,
                DependsOnSteps = [WellKnownPipelineSteps.ValidateComputeEnvironments],
                RequiredBySteps = [WellKnownPipelineSteps.BeforeStart],
            },
            new PipelineStep
            {
                Name = $"acr-login-{name}",
                Description = $"Log the container runtime in to the registry of '{name}'",
                Tags = [AcrLoginTag],
                Action = LoginToRegistryAsync,
            },
            new PipelineStep
            {
                Name = $"check-function-apps-{name}",
                Description = $"Check that the function apps of '{name}' run as root",
                Action = CheckFunctionAppsAsync,
                RequiredBySteps = [WellKnownPipelineSteps.Deploy],
            },
        ]));

        Annotations.Add(new PipelineConfigurationAnnotation(context =>
        {
            var stack = context.Model.FindPulumiStack(this);
            if (stack is null) return;

            var provision = context.GetSteps(stack, WellKnownPipelineTags.ProvisionInfrastructure);
            var deploy = context.GetSteps(stack, WellKnownPipelineTags.DeployCompute);
            var login = context.GetSteps(this, AcrLoginTag);
            login.DependsOn(provision);
            // Before anything is created or built.
            provision.DependsOn($"check-function-apps-{Name}");

            foreach (var r in context.Model.GetComputeResources().Where(IsTargeted))
            {
                context.GetSteps(r, WellKnownPipelineTags.BuildCompute).DependsOn($"check-function-apps-{Name}");
                var push = context.GetSteps(r, WellKnownPipelineTags.PushContainerImage);
                push.DependsOn(login);
                deploy.DependsOn(push);
            }

            foreach (var r in context.Model.GetBuildResources())
            {
                context.GetSteps(r, WellKnownPipelineTags.BuildCompute)
                    .RequiredBy(WellKnownPipelineSteps.Deploy)
                    .DependsOn(WellKnownPipelineSteps.DeployPrereq);
            }
        }));
    }

    /// <summary>Whether to deploy the Aspire dashboard as a site in the environment (official default: true).</summary>
    public bool EnableDashboard { get; set; } = true;

    /// <summary>Whether to create an Application Insights component (and Log Analytics workspace) and wire apps to it.</summary>
    public bool EnableApplicationInsights { get; set; }

    /// <summary>App Service plan SKU name (official default: P0V3).</summary>
    public string SkuName { get; set; } = "P0V3";

    /// <summary>App Service plan SKU tier (official default: Premium).</summary>
    public string SkuTier { get; set; } = "Premium";

    private PulumiStackResource? _resolvedStack;

    private string Identity => $"{Id}Identity";
    private string ContributorIdentity => $"{Id}ContributorIdentity";

    /// <summary>The shared pull identity; every web app uses it and is granted data-plane roles through it.</summary>
    public string PrincipalIdExpression => $"${{{Identity}.principalId}}";

    public string? PrincipalNameExpression => $"${{{Identity}.name}}";

    public string? ClientIdExpression => $"${{{Identity}.clientId}}";

    public PulumiOutputReference NameOutputReference => OutputRef("RegistryName");
    public PulumiOutputReference RegistryEndpoint => OutputRef("RegistryLoginServer");
    public PulumiOutputReference PlanId => OutputRef("PlanId");
    public PulumiOutputReference DashboardUri => OutputRef("DashboardUri");

    ReferenceExpression IContainerRegistry.Name => ReferenceExpression.Create($"{NameOutputReference}");
    ReferenceExpression IContainerRegistry.Endpoint => ReferenceExpression.Create($"{RegistryEndpoint}");
    ReferenceExpression? IContainerRegistry.Repository => null;

    public ReferenceExpression GetHostAddressExpression(EndpointReference endpointReference) =>
        GetEndpointPropertyExpression(endpointReference.Property(EndpointProperty.Host));

    public ReferenceExpression GetEndpointPropertyExpression(EndpointReferenceExpression endpointReferenceExpression)
    {
        if (!TryGetEndpointValue(endpointReferenceExpression, out var value))
            throw new InvalidOperationException(
                $"'{endpointReferenceExpression.Property}' of endpoint '{endpointReferenceExpression.Endpoint.EndpointName}' of '{endpointReferenceExpression.Endpoint.Resource.Name}' is not available: only the http and https endpoints of web apps in App Service environment '{Name}' are.");
        return ReferenceExpression.Create($"{value}");
    }

    /// <summary>
    /// The publish-time value of an endpoint property of a web app in this environment, as the official App Service publisher maps it:
    /// every http and https endpoint is served on 443 of the site's own host name. The name is written out instead of read from the
    /// site (<c>defaultHostName</c>), so that two apps can reference each other and an app its own endpoint.
    /// </summary>
    private bool TryGetEndpointValue(EndpointReferenceExpression reference, [NotNullWhen(true)] out string? value)
    {
        value = null;
        var endpoint = reference.Endpoint;
        if (!IsTargeted(endpoint.Resource) || !endpoint.Exists || endpoint.EndpointAnnotation.UriScheme is not ("http" or "https")) return false;

        var stack = _resolvedStack ?? Stack ?? throw new InvalidOperationException($"'{Name}' is not bound to a Pulumi stack yet.");
        var site = AzureNaming.Compose(AzureNameKind.WebApp, stack.ProjectName, endpoint.Resource.Name, stack.StackName, null, stack.UniqueNameSeed);
        var host = $"{site}.{AzureCloud.Current(stack).AppServiceDomain}";
        value = reference.Property switch
        {
            EndpointProperty.Url => $"https://{host}",
            EndpointProperty.Host or EndpointProperty.IPV4Host => host,
            EndpointProperty.Port => "443",
            EndpointProperty.HostAndPort => $"{host}:443",
            EndpointProperty.TargetPort => (endpoint.EndpointAnnotation.TargetPort ?? SitePort(endpoint.Resource)).ToString(CultureInfo.InvariantCulture),
            EndpointProperty.Scheme => "https",
            EndpointProperty.TlsEnabled => bool.TrueString,
            _ => null,
        };
        return value is not null;
    }

    /// <summary>The port the site's container listens on (<c>WEBSITES_PORT</c>).</summary>
    private static int SitePort(IResource r) =>
        (r.TryGetEndpoints(out var endpoints) ? endpoints.FirstOrDefault(e => e.UriScheme is "http" or "https")?.TargetPort : null) ?? 8080;

    /// <summary>
    /// Whether the site of <paramref name="r"/> puts an endpoint on the internet that isn't external: the site serves the port of
    /// the first HTTP endpoint (see <c>SitePort</c>). The official integration refuses any endpoint that isn't external; here the
    /// app is deployed, with a warning.
    /// </summary>
    internal bool IsPublicWithoutAsking(IResource r) =>
        !Annotations.OfType<PulumiPrivateLinkTargetAnnotation>().Any()
        && r.TryGetEndpoints(out var endpoints)
        && endpoints.FirstOrDefault(e => e.UriScheme is "http" or "https") is { IsExternal: false };

    // A .NET project has an arguments callback that adds nothing when publishing, so the callbacks are run to see.
    internal static async Task<bool> HasCommandLineAsync(IResource r, DistributedApplicationExecutionContext executionContext, ILogger logger, CancellationToken cancellationToken)
    {
        if (ComputeContainer.Entrypoint(r) is not null) return true;

        var args = new List<object>();
        try
        {
            foreach (var annotation in r.Annotations.OfType<CommandLineArgsCallbackAnnotation>())
                await annotation.Callback(new CommandLineArgsCallbackContext(args, r, cancellationToken) { ExecutionContext = executionContext, Logger = logger });
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The arguments are ignored anyway, so a callback that can't run here only earns the warning.
            return true;
        }

        return args.Count > 0;
    }

    private PulumiOutputReference OutputRef(string suffix) =>
        _resolvedStack is { } stack ? Output(stack, suffix) : Output(suffix);

    private bool IsTargeted(IResource r) =>
        r.Annotations.OfType<DeploymentTargetAnnotation>().Any(a => a.ComputeEnvironment == this);

    string IPulumiPublicEndpointEnvironment.GetPublicHostExpression(EndpointReference endpoint, DistributedApplicationModel model)
    {
        if (!endpoint.Exists || endpoint.EndpointAnnotation.UriScheme is not ("http" or "https"))
            throw new InvalidOperationException($"'{endpoint.EndpointName}' is not an http or https endpoint of '{endpoint.Resource.Name}'.");
        // Same condition as the publicNetworkAccess: Disabled set on the workload sites.
        if (Annotations.OfType<PulumiPrivateLinkTargetAnnotation>().Any())
            throw new InvalidOperationException(
                $"Environment '{Name}' of '{endpoint.Resource.Name}' has public network access disabled (private link). Use a URL that reaches it, such as Front Door's GetEndpointUrl.");
        return $"${{{AppId(endpoint.Resource)}.defaultHostName}}";
    }

    // A step of its own rather than part of making the program, which destroy does too.
    private async Task CheckFunctionAppsAsync(PipelineStepContext ctx)
    {
        foreach (var r in ctx.Model.GetComputeResources().Where(IsTargeted).Where(r => r.HasAnnotationOfType<PulumiFunctionAppAnnotation>()))
            await RequireRootContainerAsync(r, ctx.CancellationToken);
    }

    // Without App Service's storage, /home belongs to root and the Functions host can't create /home/data, so it doesn't start
    // as the non-root user a .NET image runs as. The user can only be set where the image is built, in the project.
    private static async Task RequireRootContainerAsync(IResource r, CancellationToken cancellationToken)
    {
        // A Dockerfile, not the project, says what user its image runs as.
        if (r.HasAnnotationOfType<DockerfileBuildAnnotation>()) return;
        if (r.Annotations.OfType<IProjectMetadata>().LastOrDefault() is not { ProjectPath: var project }) return;

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(project)! };
        foreach (var argument in (string[])["msbuild", project, "-getProperty:ContainerUser", "-p:Configuration=Release"]) start.ArgumentList.Add(argument);
        using var msbuild = Process.Start(start)!;
        var output = msbuild.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = msbuild.StandardError.ReadToEndAsync(cancellationToken);
        await msbuild.WaitForExitAsync(cancellationToken);

        if (msbuild.ExitCode != 0)
            throw new InvalidOperationException($"Could not read ContainerUser from {project}: {await output}{await errors}");
        if ((await output).Trim() is not ("root" or "0"))
            throw new InvalidOperationException($"{r.Name} is a function app on App Service, where its host only starts as root. Add <ContainerUser>root</ContainerUser> to {Path.GetFileName(project)}.");
    }

    private Task LoginToRegistryAsync(PipelineStepContext ctx) =>
        CommandLineTool.LoginToRegistryAsync(ctx, OutputRef("RegistryName"), OutputRef("SubscriptionId"));

    private Task PrepareDeploymentTargetsAsync(PipelineStepContext ctx)
    {
        if (!ctx.ExecutionContext.IsPublishMode) return Task.CompletedTask;

        _resolvedStack = ResolveStack(ctx);

        foreach (var r in ctx.Model.GetComputeResources())
        {
            var explicitEnv = r.GetComputeEnvironment();
            if (explicitEnv is not null && explicitEnv != this) continue;
            if (IsTargeted(r)) continue;

            r.Annotations.Add(new DeploymentTargetAnnotation(new PulumiWebSiteResource(r.Name, r))
            {
                ContainerRegistry = this,
                ComputeEnvironment = this,
            });

            r.Annotations.Add(new ContainerImagePushOptionsCallbackAnnotation(c =>
            {
                c.Options.RemoteImageName = r.Name.ToLowerInvariant();
                c.Options.RemoteImageTag = _resolvedStack.DeployTag;
            }));
        }

        return Task.CompletedTask;
    }

    protected override async Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
        var stack = _resolvedStack ?? ResolveStack(context);
        var tags = new Dictionary<string, object?> { ["aspire-resource-name"] = Name };
        program.AddClientConfig();

        // Container registry (the official integration creates a "<name>-acr" registry; Basic SKU).
        program.AddInfraResource($"{Id}Registry", "azure-native:containerregistry:Registry", new()
        {
            ["type"] = "azure-native:containerregistry:Registry",
            ["properties"] = new Dictionary<string, object?>
            {
                ["registryName"] = NameFor(AzureNameKind.ContainerRegistry, "acr"),
                ["resourceGroupName"] = resourceGroup,
                ["location"] = location,
                ["sku"] = new Dictionary<string, object?> { ["name"] = "Basic" },
                ["tags"] = tags,
            },
        });

        // Pull identity + AcrPull on the registry.
        program.AddUserAssignedIdentity(Identity, resourceGroup, location, NameFor(AzureNameKind.UserAssignedIdentity, "mi"));
        var acrPull = program.AddRoleAssignment($"{Id}AcrPull", PrincipalIdExpression, AzureRoleDefinitions.AcrPull, $"${{{Id}Registry.id}}");

        // Linux App Service plan.
        program.AddInfraResource($"{Id}Plan", "azure-native:web:AppServicePlan", new()
        {
            ["type"] = "azure-native:web:AppServicePlan",
            ["properties"] = new Dictionary<string, object?>
            {
                ["name"] = NameFor(AzureNameKind.AppServicePlan, "plan"),
                ["resourceGroupName"] = resourceGroup,
                ["location"] = location,
                ["kind"] = "Linux",
                ["reserved"] = true,
                ["perSiteScaling"] = true,
                ["sku"] = new Dictionary<string, object?> { ["name"] = SkuName, ["tier"] = SkuTier },
            },
        });

        // Website contributor identity (Reader on the resource group), used by the dashboard to discover the environment.
        program.AddUserAssignedIdentity(ContributorIdentity, resourceGroup, location, NameFor(AzureNameKind.UserAssignedIdentity, "contributor-mi"));
        program.AddRoleAssignment($"{Id}ContributorReader", $"${{{ContributorIdentity}.principalId}}", AzureRoleDefinitions.Reader, ResourceGroupIdExpression);

        if (EnableApplicationInsights)
        {
            program.AddInfraResource($"{Id}Logs", "azure-native:operationalinsights:Workspace", new()
            {
                ["type"] = "azure-native:operationalinsights:Workspace",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["workspaceName"] = NameFor(AzureNameKind.LogAnalyticsWorkspace, "law"),
                    ["resourceGroupName"] = resourceGroup,
                    ["location"] = location,
                    ["retentionInDays"] = 30,
                    ["sku"] = new Dictionary<string, object?> { ["name"] = "PerGB2018" },
                    ["tags"] = tags,
                },
            });
            program.AddInfraResource($"{Id}AppInsights", "azure-native:applicationinsights:Component", new()
            {
                ["type"] = "azure-native:applicationinsights:Component",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["resourceName"] = NameFor(AzureNameKind.ApplicationInsights, "appi"),
                    ["resourceGroupName"] = resourceGroup,
                    ["location"] = location,
                    ["applicationType"] = "web",
                    ["kind"] = "web",
                    ["workspaceResourceId"] = $"${{{Id}Logs.id}}",
                    ["tags"] = tags,
                },
            });
            program.Outputs[$"{Id}LogAnalyticsWorkspaceId"] = $"${{{Id}Logs.id}}";
            program.Outputs[$"{Id}AppInsightsConnectionString"] = new Dictionary<string, object?>
            {
                ["fn::secret"] = $"${{{Id}AppInsights.connectionString}}",
            };
        }

        if (EnableDashboard)
        {
            program.AddInfraResource($"{Id}Dashboard", "azure-native:web:WebApp", new()
            {
                ["type"] = "azure-native:web:WebApp",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["name"] = NameFor(AzureNameKind.WebApp, "dashboard"),
                    ["resourceGroupName"] = resourceGroup,
                    ["location"] = location,
                    ["kind"] = "app,linux,aspiredashboard",
                    ["serverFarmId"] = $"${{{Id}Plan.id}}",
                    ["httpsOnly"] = true,
                    ["identity"] = UserAssigned(ContributorIdentity),
                    ["siteConfig"] = new Dictionary<string, object?>
                    {
                        ["numberOfWorkers"] = 1,
                        ["linuxFxVersion"] = "ASPIREDASHBOARD|1.0",
                        ["acrUseManagedIdentityCreds"] = true,
                        ["acrUserManagedIdentityID"] = $"${{{Identity}.clientId}}",
                        ["alwaysOn"] = true,
                        ["http20Enabled"] = true,
                        ["http20ProxyFlag"] = 1,
                        ["appSettings"] = Settings(
                            ("DASHBOARD__FRONTEND__AUTHMODE", "Unsecured"),
                            ("DASHBOARD__OTLP__AUTHMODE", "Unsecured"),
                            ("DASHBOARD__OTLP__SUPPRESSUNSECUREDTELEMETRYMESSAGE", "true"),
                            ("DASHBOARD__RESOURCESERVICECLIENT__AUTHMODE", "Unsecured"),
                            ("DASHBOARD__UI__DISABLEIMPORT", "true"),
                            ("WEBSITES_PORT", "5000"),
                            ("HTTP20_ONLY_PORT", "4317"),
                            ("WEBSITE_START_SCM_WITH_PRELOAD", "true"),
                            ("AZURE_CLIENT_ID", $"${{{ContributorIdentity}.clientId}}"),
                            ("ALLOWED_MANAGED_IDENTITIES", $"${{{Identity}.clientId}}"),
                            ("ASPIRE_ENVIRONMENT_NAME", Name)),
                    },
                    ["tags"] = tags,
                },
            });
            program.Outputs[$"{Id}DashboardUri"] = $"https://${{{Id}Dashboard.defaultHostName}}";
        }

        program.Outputs[$"{Id}PlanName"] = $"${{{Id}Plan.name}}";
        program.Outputs[$"{Id}PlanId"] = $"${{{Id}Plan.id}}";
        program.Outputs[$"{Id}ResourceGroup"] = resourceGroup;
        program.Outputs[$"{Id}SubscriptionId"] = AzureSubscription;
        program.Outputs[$"{Id}RegistryName"] = $"${{{Id}Registry.name}}";
        program.Outputs[$"{Id}RegistryLoginServer"] = $"${{{Id}Registry.loginServer}}";
        program.Outputs[$"{Id}RegistryManagedIdentityId"] = $"${{{Identity}.id}}";
        program.Outputs[$"{Id}RegistryManagedIdentityClientId"] = $"${{{Identity}.clientId}}";
        program.Outputs[$"{Id}WebsiteContributorManagedIdentityId"] = $"${{{ContributorIdentity}.id}}";
        program.Outputs[$"{Id}WebsiteContributorManagedIdentityPrincipalId"] = $"${{{ContributorIdentity}.principalId}}";

        var apps = new List<(IResource Resource, DashboardTelemetry Telemetry, string? NoSidecar)>();
        foreach (var r in context.Model.GetComputeResources().Where(IsTargeted))
        {
            using var appScope = program.BeginResource(r);
            var (site, telemetry, noSidecar) = await BuildWebAppAsync(program, r, stack, context, resourceGroup, location, acrPull, tags);
            program.AddAppResource(AppId(r), site);
            apps.Add((r, telemetry, noSidecar));
            if (!EnableDashboard) continue;
            if (noSidecar is null) telemetry.AddContainer(program, acrPull);
            // Lets the dashboard read the app, as the official integration does. It waits for the site, so it is made with the apps.
            program.AddRoleAssignment(DashboardRoleId(r), $"${{{ContributorIdentity}.principalId}}", AzureRoleDefinitions.WebsiteContributor, $"${{{AppId(r)}.id}}");
        }

        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);

        foreach (var (_, telemetry, _) in apps) telemetry.RemoveRepeatedSettings(program);
        foreach (var (r, _, _) in apps) RefuseHyphenatedSettings(program, r);
        if (EnableDashboard) CompleteDashboard(program, context.Logger, apps);
    }

    // Azure refuses the whole site for one such name, at deploy and without saying which resource to change. Checked after
    // the callbacks, which may rename or remove a setting.
    private static void RefuseHyphenatedSettings(PulumiProgram program, IResource r)
    {
        if (new Provisioning.PulumiInfrastructure(program).TryGetResource(AppId(r.Name))?.Get("siteConfig.appSettings") is not IEnumerable<object?> settings) return;
        var hyphenated = settings.OfType<IDictionary<string, object?>>()
            .Select(s => s.TryGetValue("name", out var name) ? name as string : null)
            .OfType<string>().Where(name => name.Contains('-')).Order(StringComparer.Ordinal).ToList();
        if (hyphenated.Count > 0)
            throw new InvalidOperationException(
                $"App Service allows no hyphen in the name of an app setting, and {r.Name} has {string.Join(", ", hyphenated)}. " +
                "A reference puts the referenced resource's name in the setting: name that resource without hyphens, " +
                "or pass the value under a name of your own with WithEnvironment.");
    }

    private void CompleteDashboard(PulumiProgram program, ILogger logger, List<(IResource Resource, DashboardTelemetry Telemetry, string? NoSidecar)> apps)
    {
        foreach (var (r, telemetry, noSidecar) in apps)
        {
            if (telemetry.Complete(program, DashboardHost, $"${{{Identity}.clientId}}", noSidecar) is { } reason)
                logger.LogWarning("{Resource} gets no telemetry sidecar ({Reason}), so its logs, traces and metrics are not expected to reach the dashboard.", r.Name, reason);
        }

        // Pulumi starts nothing new after a failure, and a site that was switched to site containers is down until it has one. So the
        // roles, which Azure may refuse, come after every app.
        var infra = new Provisioning.PulumiInfrastructure(program);
        var running = apps.SelectMany(a => new[] { AppId(a.Resource), MainContainerId(a.Resource.Name) }).Where(id => infra.TryGetResource(id) is not null).ToList();
        foreach (var (r, _, _) in apps)
        {
            if (infra.TryGetResource(AppId(r)) is null) program.Resources.Remove(DashboardRoleId(r));
            else if (infra.TryGetResource(DashboardRoleId(r)) is { } role) running.ForEach(id => role.DependsOn(id));
        }
    }

    private string DashboardHost => $"${{{Id}Dashboard.defaultHostName}}";

    private string DashboardRoleId(IResource r) => $"{AppId(r)}DashboardContributor";

    private const string AzureSubscription = PulumiAzureProgramExtensions.SubscriptionId;

    private string AppId(IResource r) => AppId(r.Name);

    /// <summary>Program id of the web app emitted for the compute resource with the given Aspire name.</summary>
    internal static string AppId(string computeResourceName) => $"{PulumiAzureProgramExtensions.ToPulumiId(computeResourceName)}Site";

    /// <summary>Program id of the main site container of the web app, which only apps with the telemetry sidecar have.</summary>
    internal static string MainContainerId(string computeResourceName) => $"{AppId(computeResourceName)}Container";

    /// <summary>Program id of the App Service plan.</summary>
    internal string PlanResourceId => $"{Id}Plan";

    // The longest app setting name Azure accepts.
    private const int MaxSettingName = 100;

    private static Dictionary<string, object?> UserAssigned(string identityId) => new()
    {
        ["type"] = "UserAssigned",
        ["userAssignedIdentities"] = new List<object?> { $"${{{identityId}.id}}" },
    };

    private static List<object?> Settings(params (string Name, string Value)[] settings) =>
        settings.Select(s => (object?)new Dictionary<string, object?> { ["name"] = s.Name, ["value"] = s.Value }).ToList();

    // A connection name with a hyphen also comes under a name without one, which the Aspire client integrations read too.
    // As upstream, only that one is kept, with the value of the original.
    private static void UsePortableConnectionStringNames(Dictionary<string, object> variables)
    {
        var aliases = variables.Values.OfType<ConnectionStringReference>()
            .Select(reference => reference.EnvironmentVariableNames)
            // Only a hyphen: the portable name differs for other names too, which App Service takes as they are.
            .Where(names => names is { IsExplicit: false } && names.OriginalName.Contains('-')
                && variables.ContainsKey(names.PortableName))
            .Distinct()
            .ToList();
        foreach (var alias in aliases)
            if (variables.Remove(alias.OriginalName, out var value))
                variables[alias.PortableName] = value;
    }

    private static bool IsAzureRegistryImage(string image) =>
        image.Split('/')[0] is var host && new[] { ".azurecr.io", ".azurecr.us", ".azurecr.cn" }.Any(d => host.EndsWith(d, StringComparison.OrdinalIgnoreCase));

    private async Task<(Dictionary<string, object?> Site, DashboardTelemetry Telemetry, string? NoSidecar)> BuildWebAppAsync(PulumiProgram program, IResource r, PulumiStackResource stack, PipelineStepContext ctx,
        string resourceGroup, string location, string acrPull, Dictionary<string, object?> tags)
    {
        var appName = r.Name.ToLowerInvariant();
        var siteName = NameForChild(AzureNameKind.WebApp, r.Name);

        // Also catches secrets an environment callback reads itself.
        using var resourceSecrets = PulumiSecretScope.Begin();
        var envVars = new Dictionary<string, object>();
        var envContext = new EnvironmentCallbackContext(ctx.ExecutionContext, r, envVars, ctx.CancellationToken);
        foreach (var a in r.Annotations.OfType<EnvironmentCallbackAnnotation>())
            await a.Callback(envContext);
        UsePortableConnectionStringNames(envVars);

        var targetPort = SitePort(r);
        var values = new ComputeValueResolver(TryGetEndpointValue);

        var settings = new List<object?>();
        // Setting names of the app itself, also those that have no value yet. Compared without regard to case.
        var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string value)
        {
            settings.Add(new Dictionary<string, object?> { ["name"] = name, ["value"] = value });
            own.Add(name);
        }

        // A setting of the environment. The app's own of that name wins.
        var added = new List<object?>();
        void AddDefault(string name, string value)
        {
            if (own.Contains(name)) return;
            var setting = new Dictionary<string, object?> { ["name"] = name, ["value"] = value };
            settings.Add(setting);
            added.Add(setting);
        }

        foreach (var (key, value) in envVars)
        {
            // Endpoint-reference ports can't be resolved at publish time; the site listens on WEBSITES_PORT.
            if (key is "HTTP_PORTS")
            {
                Add(key, targetPort.ToString());
                continue;
            }

            // App Service refuses such a name. The Aspire client integrations' settings, which are the ones that get this long (a
            // function app gets one for every client of a referenced resource), are left out; any other is the app's own to shorten.
            if (key.Length > MaxSettingName && key.StartsWith("Aspire__", StringComparison.Ordinal))
            {
                ctx.Logger.LogWarning("{Resource}: the setting {Setting} is left out, because App Service allows {Max} characters in a name. An app that uses that client fails when it starts: give it a shorter connection name, such as WithReference(source, connectionName: \"eh\") on a function app.", r.Name, key, MaxSettingName);
                continue;
            }

            // TLS ends at the App Service front end, so the container must not be told to bind HTTPS. Literal values pass through.
            if (value is not string && ComputeContainer.IsListenerSetting(key)) continue;

            string? resolved;
            using var valueSecrets = PulumiSecretScope.Begin();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.CancellationToken);
                timeout.CancelAfter(PulumiDeferral.ValueTimeout);
                resolved = await values.ResolveAsync(value, timeout.Token);
            }
            catch (Exception e) when (e is not PulumiStackNotBoundException && (e is not OperationCanceledException || !ctx.CancellationToken.IsCancellationRequested))
            {
                // Outputs of infrastructure that doesn't exist yet resolve after the provision pass, when deploy regenerates the program.
                program.DeferEnvironmentVariable(ctx.Logger, stack, key, r.Name, e);
                own.Add(key);
                continue;
            }

            if (resolved is null) continue;
            var secret = valueSecrets.ReadSecret || resourceSecrets.ContainsSecret(resolved) || program.HoldsSecretParameter(value, resolved);
            // Resolved values are plain text here, so any "${" in one is not an expression.
            Add(key, secret && resolved.Length > 0 ? program.AddSecretValue(AppId(r.Name) + key, resolved) : ComputeContainer.EscapeLiteral(resolved));
        }

        AddDefault("WEBSITES_PORT", targetPort.ToString(CultureInfo.InvariantCulture));
        AddDefault("AZURE_CLIENT_ID", $"${{{Identity}.clientId}}");
        // The app's own setting wins, such as a reference to another Application Insights. envVars also holds the deferred ones.
        if (EnableApplicationInsights && !envVars.ContainsKey("APPLICATIONINSIGHTS_CONNECTION_STRING"))
            AddDefault("APPLICATIONINSIGHTS_CONNECTION_STRING", $"${{{Id}AppInsights.connectionString}}");
        var isFunctions = r.HasAnnotationOfType<PulumiFunctionAppAnnotation>();
        // The platform adds the telemetry sidecar only to a site that runs site containers, which these can't do. Callbacks can add
        // more reasons (DashboardTelemetry). Microsoft says national clouds don't support them yet.
        var noSidecar = isFunctions ? "it is a function app"
            : own.Any(DashboardTelemetry.IsRegistrySetting) ? DashboardTelemetry.RegistryReason
            : !AzureCloud.TryGetCurrent(stack, out var cloud) || cloud != AzureCloud.Public ? "it is outside the public Azure cloud"
            : null;
        if (EnableDashboard)
        {
            AddDefault("OTEL_SERVICE_NAME", appName);
            // The protocol belongs to the endpoint: an app that sends its telemetry elsewhere chooses its own.
            if (!own.Contains("OTEL_EXPORTER_OTLP_ENDPOINT")) AddDefault("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc");
            AddDefault("OTEL_EXPORTER_OTLP_ENDPOINT", DashboardTelemetry.ClassicEndpoint(DashboardHost));
            AddDefault("ASPIRE_ENVIRONMENT_NAME", Name);
        }

        // A function app is its own kind of site. The app is in the image, so App Service's storage must not be mounted over
        // /home, where it would hide it. The app's own settings win. For other apps the setting is left out, as before: App Service
        // then mounts its storage in both container modes, and turning it off would take files kept in /home away from an app.
        if (isFunctions)
        {
            AddDefault("FUNCTIONS_EXTENSION_VERSION", "~4");
            AddDefault("WEBSITES_ENABLE_APP_SERVICE_STORAGE", "false");
        }

        var siteConfig = new Dictionary<string, object?> { ["numberOfWorkers"] = 1 };
        var prebuiltImage = ComputeContainer.PrebuiltImage(r);
        var image = prebuiltImage ?? $"${{{Id}Registry.loginServer}}/{appName}:{stack.DeployTag}";
        siteConfig["linuxFxVersion"] = "DOCKER|" + image;
        // The identity is only for pulls from an Azure container registry; a public image is pulled anonymously.
        if (prebuiltImage is null || IsAzureRegistryImage(prebuiltImage))
        {
            siteConfig["acrUseManagedIdentityCreds"] = true;
            siteConfig["acrUserManagedIdentityID"] = $"${{{Identity}.clientId}}";
        }
        siteConfig["alwaysOn"] = true;
        siteConfig["http20Enabled"] = true;
        siteConfig["appSettings"] = settings;
        // App Service has one health check path: the liveness probe's when there is one, as upstream.
        if (ComputeContainer.EndpointProbes(r).OrderBy(p => p.Type == ProbeType.Liveness ? 0 : 1).FirstOrDefault() is { } probe)
            siteConfig["healthCheckPath"] = ComputeContainer.EscapeLiteral(probe.Path);

        if (await HasCommandLineAsync(r, ctx.ExecutionContext, ctx.Logger, ctx.CancellationToken))
            ctx.Logger.LogWarning("The entrypoint and command-line arguments of {Resource} are not supported on App Service and are ignored.", r.Name);

        if (IsPublicWithoutAsking(r))
            ctx.Logger.LogWarning("{Resource} publishes an endpoint that is not external, but App Service gives every app a public address, so it is reachable from the internet. Protect it with authentication, or deploy it and the apps that call it to a Container Apps environment to keep it internal.", r.Name);

        var siteProps = new Dictionary<string, object?>
            {
                ["name"] = siteName,
                ["resourceGroupName"] = resourceGroup,
                ["location"] = location,
                ["kind"] = isFunctions ? "functionapp,linux,container" : "app,linux,container",
                ["serverFarmId"] = $"${{{Id}Plan.id}}",
                ["httpsOnly"] = true,
                ["identity"] = UserAssigned(Identity),
                ["siteConfig"] = siteConfig,
                ["tags"] = new Dictionary<string, object?>(tags) { ["aspire-resource-name"] = r.Name },
            };

        // Private Link from Front Door (WithAzureFrontDoorPrivateLink): workload sites are only reachable privately.
        // The dashboard site is left unchanged (use WithDashboard(false) if it isn't needed).
        if (Annotations.OfType<PulumiPrivateLinkTargetAnnotation>().Any())
        {
            siteProps["publicNetworkAccess"] = "Disabled";
        }

        var site = new Dictionary<string, object?>
        {
            ["type"] = "azure-native:web:WebApp",
            ["properties"] = siteProps,
            ["options"] = new Dictionary<string, object?>
            {
                ["dependsOn"] = new List<object?> { $"${{{acrPull}}}" },
            },
        };
        return (site, new DashboardTelemetry(r.Name, targetPort, added), noSidecar);
    }
}

/// <summary>Deployment target that represents the web app Pulumi creates for a compute resource.</summary>
public sealed class PulumiWebSiteResource(string name, IResource targetResource) : Resource(name)
{
    public IResource TargetResource { get; } = targetResource;
}
