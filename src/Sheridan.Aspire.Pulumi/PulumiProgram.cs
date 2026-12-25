using System.Text;
using System.Text.Json.Nodes;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;

namespace Sheridan.Aspire.Pulumi;

/// <summary>A resource that adds Pulumi YAML resources to a stack's generated program.</summary>
public interface IPulumiProgramContributor : IResource
{
    /// <summary>The stack this contributes to; null means every stack in the AppHost.</summary>
    PulumiStackResource? Stack { get; }

    Task ContributeAsync(PulumiProgram program, PipelineStepContext context);
}

public sealed class PulumiProgram
{
    public Dictionary<string, object?> Configuration { get; } = [];
    public PulumiProgramSection Variables { get; }
    public PulumiProgramSection Resources { get; }
    public PulumiProgramSection Outputs { get; }

    /// <summary>
    /// The provider versions written into the program, by package name (<c>azure-native</c>). Starts with the versions the
    /// packages are tested with; see <c>WithProviderVersion</c> on the stack. The short <c>fn::package:module:function</c>
    /// form of an invoke has no place for one, so use <c>fn::invoke</c>.
    /// </summary>
    public Dictionary<string, string> ProviderVersions { get; } = new(PulumiProviderVersions.Defaults);

    /// <summary>Error texts after which <c>pulumi up</c> is run again (<see cref="RetryUpOn"/>).</summary>
    internal HashSet<string> TransientErrors { get; } = [];

    /// <summary>
    /// Runs <c>pulumi up</c> again, after a wait, when it fails and its output holds <paramref name="error"/>. For a failure that
    /// passes by itself, such as a new role assignment that has not taken effect yet.
    /// </summary>
    public void RetryUpOn(string error)
    {
        ArgumentException.ThrowIfNullOrEmpty(error);
        TransientErrors.Add(error);
    }

    /// <summary>The resources that only move to another provider, and the names they must not read, while a provision program is rendered.</summary>
    private readonly HashSet<string> _ignoreChanges = [];
    private readonly HashSet<string> _absent = [];
    private IReadOnlyDictionary<string, JsonObject> _oldInputs = new Dictionary<string, JsonObject>();
    /// <summary>The kept resources of a provision program, written with their old inputs.</summary>
    private readonly HashSet<string> _kept = [];
    /// <summary>What each untargeted app has to be ordered after while a provision program is rendered, beyond what it refers to.</summary>
    private readonly Dictionary<string, List<string>> _oldDependencies = [];

    public PulumiProgram()
    {
        Variables = new(this, "variable");
        Resources = new(this, "resource");
        Outputs = new(this, "output");
    }

    /// <summary>The Aspire resource whose definitions are being added, to name it when an id is already in use.</summary>
    internal IResource? Source { get; private set; }

    private readonly Dictionary<string, IResource> _configurationOwners = [];

    /// <summary>
    /// Records that a config key holds the value of <paramref name="owner"/>, usually a parameter. The key is made from its name, so
    /// this throws when it already belongs to another resource, or is <c>location</c>, which holds the stack's Azure region.
    /// </summary>
    public void ClaimConfigurationKey(string key, IResource owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (key == "location")
            throw new InvalidOperationException($"'{owner.Name}' can't be passed to the Pulumi program: its config key '{key}' holds the stack's Azure region. Rename '{owner.Name}'.");
        if (_configurationOwners.TryGetValue(key, out var other) && other != owner)
            throw new InvalidOperationException(
                $"The Pulumi config key '{key}' is used twice: by '{other.Name}' and by '{owner.Name}'. Keys are made from the Aspire names without separators, so rename one of the two.");
        _configurationOwners[key] = owner;
    }

    /// <summary>Whether definitions can be replaced (<see cref="BeginReplacing"/>).</summary>
    internal bool ReplacesDefinitions { get; private set; }

    /// <summary>
    /// Attributes everything added until the returned scope is disposed to <paramref name="resource"/>. The pipeline does this for each
    /// contributor; a contributor does it for its children, so that an error about an id that is used twice names them.
    /// </summary>
    public IDisposable BeginResource(IResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        var previous = Source;
        Source = resource;
        return new Scope(() => Source = previous);
    }

    /// <summary>Allows replacing existing definitions until the returned scope is disposed (user callbacks that edit the program).</summary>
    public IDisposable BeginReplacing()
    {
        var previous = ReplacesDefinitions;
        ReplacesDefinitions = true;
        return new Scope(() => ReplacesDefinitions = previous);
    }

    private sealed class Scope(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    private readonly Dictionary<string, string> _secretValues = [];

    /// <summary>
    /// Values added with <see cref="AddSecretValue"/>, by config key. They are not part of the program: the pipeline stores
    /// them as encrypted stack config before it runs Pulumi.
    /// </summary>
    public IReadOnlyDictionary<string, string> SecretValues => _secretValues;

    /// <summary>
    /// Passes a secret value to the program without writing it to <c>Pulumi.yaml</c>: declares a secret config key named after
    /// <paramref name="name"/> and returns the <c>${key}</c> expression to use in place of the value.
    /// </summary>
    public string AddSecretValue(string name, string value)
    {
        var baseKey = "aspireSecret" + new string([.. name.Where(char.IsAsciiLetterOrDigit)]);
        var key = baseKey;
        for (var i = 2; Configuration.ContainsKey(key) && !(_secretValues.TryGetValue(key, out var existing) && existing == value); i++)
            key = $"{baseKey}{i}";
        _secretValues[key] = value;
        Configuration[key] = new Dictionary<string, object?> { ["type"] = "string", ["secret"] = true };
        return $"${{{key}}}";
    }

    private readonly List<string> _secretParameters = [];

    /// <summary>Reads the model's secret parameters, so <see cref="HoldsSecretParameter"/> also sees one an environment callback read itself.</summary>
    internal async Task LoadSecretParametersAsync(DistributedApplicationModel model, CancellationToken cancellationToken)
    {
        foreach (var parameter in model.Resources.OfType<ParameterResource>().Where(p => p.Secret))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                if (await parameter.GetValueAsync(timeout.Token) is { } value) _secretParameters.Add(value);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // No value: whatever uses it fails to resolve too, and there is nothing to keep out of the program.
            }
        }
    }

    /// <summary>
    /// Whether an environment value needs <see cref="AddSecretValue"/> because of a secret parameter: <paramref name="source"/>
    /// is composed from one (<c>ReferenceExpression</c>, connection string), or <paramref name="resolved"/> contains the value of
    /// one in the model (an environment callback read it itself).
    /// </summary>
    public bool HoldsSecretParameter(object? source, string resolved) =>
        ReferencesSecretParameter(source) || _secretParameters.Any(s => PulumiSecretScope.Holds(resolved, s));

    /// <summary>
    /// For a string that keeps <c>${...}</c> expressions, so it cannot be a secret config value as a whole: replaces each secret
    /// written into it as text (of a secret parameter, or an output read in <paramref name="scope"/>; 8 characters or more) with
    /// an <see cref="AddSecretValue"/> expression.
    /// </summary>
    public string AddSecretValuesWithin(string name, string interpolated, PulumiSecretScope scope)
    {
        var secrets = _secretParameters.Concat(scope.Values)
            .Where(s => s.Length >= PulumiSecretScope.MinimumGuardedLength)
            .SelectMany(s => new[] { s, Uri.EscapeDataString(s) }) // written with the 'uri' format specifier
            .Distinct()
            .OrderByDescending(s => s.Length)
            .ToList();
        if (secrets.Count == 0) return interpolated;
        // The secrets first, then the program's own expressions (config, resource outputs), which are matched only to be skipped.
        // Literal text such as "${NAME:-value}" is not one, and can hold a secret.
        var pattern = string.Join('|', secrets.Select(System.Text.RegularExpressions.Regex.Escape).Append(@"\$\{(?:aspireSecret[A-Za-z0-9]+|[A-Za-z0-9]+(?:\.[A-Za-z0-9]+)+)\}"));
        return System.Text.RegularExpressions.Regex.Replace(interpolated, pattern,
            m => secrets.Contains(m.Value) ? AddSecretValue(name, m.Value) : m.Value);
    }

    private static bool ReferencesSecretParameter(object? value) => value switch
    {
        // Before IResourceWithConnectionString: a connection string parameter is both.
        ParameterResource p => p.Secret,
        ReferenceExpression { IsConditional: true } e => ReferencesSecretParameter(e.WhenTrue) || ReferencesSecretParameter(e.WhenFalse),
        ReferenceExpression e => e.ValueProviders.Any(ReferencesSecretParameter),
        ConnectionStringReference c => ReferencesSecretParameter(c.Resource.ConnectionStringExpression),
        IResourceWithConnectionString r => ReferencesSecretParameter(r.ConnectionStringExpression),
        _ => false,
    };

    /// <summary>
    /// Whether the program has a compute half (apps, workloads, anything that needs images pushed or that consumes
    /// infrastructure outputs), so the pipeline needs a provision pass before the deploy pass.
    /// </summary>
    public bool HasApps { get; set; }

    private readonly List<Action> _completions = [];

    /// <summary>
    /// Registers work to run once every contributor has added its resources, e.g. to read an output another contributor
    /// declares (contributors run in model order, so it may not exist yet).
    /// </summary>
    public void OnCompleted(Action action)
    {
        var source = Source;
        _completions.Add(() =>
        {
            using var _ = source is null ? null : BeginResource(source);
            action();
        });
    }

    private readonly List<Func<string?>> _checks = [];

    private readonly List<(string Resource, List<string> Candidates)> _orderings = [];

    /// <summary>
    /// Asks for <paramref name="resource"/> to depend on those of <paramref name="candidates"/> that it can follow: not one
    /// that (transitively) reads it, which would be a cycle, and not one that waits for an app, which would hold the resource
    /// back from the provision pass with it. Names that the program doesn't declare are ignored. Applied once output
    /// references have their names, so that the reads they make are seen.
    /// </summary>
    public void OrderAfter(string resource, IEnumerable<string> candidates) => _orderings.Add((resource, candidates.ToList()));

    internal void ApplyOrderings()
    {
        foreach (var (resource, candidates) in _orderings) Order(resource, candidates);
        _orderings.Clear();
    }

    private void Order(string resource, List<string> candidates)
    {
        if (!Resources.TryGetValue(resource, out var value) || value is not IDictionary<string, object?> map) return;
        var readers = new HashSet<string> { resource };
        Close(readers, Resources, Variables);
        var appSide = AppSide();
        var after = candidates
            .Where(c => Resources.ContainsKey(c) && !readers.Contains(c) && !appSide.Contains(c))
            .Select(c => (object?)$"${{{c}}}")
            .ToList();
        if (after.Count == 0) return;

        var options = map.TryGetValue("options", out var o) && Normalize(o) is IDictionary<string, object?> existing
            ? new Dictionary<string, object?>(existing) : [];
        var dependsOn = options.TryGetValue("dependsOn", out var d) && Normalize(d) is IEnumerable<object?> given ? given.ToList() : [];
        options["dependsOn"] = dependsOn.Union(after).ToList();
        map["options"] = options;
    }

    /// <summary>Registers a check of the finished program, which returns what is wrong with it, or null.</summary>
    internal void AddCheck(Func<string?> check) => _checks.Add(check);

    /// <summary>Whether an output of this program reads an app, directly or through other resources, so that it has no value before the app is deployed.</summary>
    internal bool OutputDependsOnApp(string name) => Outputs.TryGetValue(name, out var value) && ReferencedNames(value).Overlaps(AppSide());

    /// <summary>
    /// Runs the <see cref="OnCompleted"/> actions and then the checks of the finished program, and throws when one fails; the
    /// pipeline calls this after the last contributor.
    /// </summary>
    public void Complete()
    {
        foreach (var action in _completions) action();
        _completions.Clear();
        ThrowIfNameIsShared();
        var problems = _checks.Select(check => check()).OfType<string>().ToList();
        _checks.Clear();
        if (problems.Count > 0)
            throw new InvalidOperationException(
                "The infrastructure is provisioned, but these values could not be resolved, so the apps are not deployed:" +
                string.Concat(problems.Select(p => $"{Environment.NewLine}- {p}")));
    }

    /// <summary>Config entries, variables and resources share one namespace: Pulumi reads <c>${name}</c> from any of them.</summary>
    private void ThrowIfNameIsShared()
    {
        string Users(string name) => string.Join(" and by ", new[]
        {
            !Configuration.ContainsKey(name) ? null : _configurationOwners.TryGetValue(name, out var owner) ? $"the config entry of '{owner.Name}'" : "a config entry",
            Variables.ContainsKey(name) ? $"a variable of {Variables.Describe(name)}" : null,
            Resources.ContainsKey(name) ? Resources.Describe(name) : null,
        }.OfType<string>());
        var shared = Resources.Keys.Where(n => Variables.ContainsKey(n) || Configuration.ContainsKey(n)).Concat(Variables.Keys.Where(Configuration.ContainsKey)).ToList();
        if (shared.Count > 0)
            throw new InvalidOperationException(
                $"These names are used by more than one config entry, variable or resource of the Pulumi program: {string.Join("; ", shared.Distinct().Select(n => $"'{n}' by {Users(n)}"))}. " +
                "They are made from the names of Aspire resources and parameters without separators, so rename one of those.");
    }

    private readonly HashSet<string> _appResources = [];
    private readonly HashSet<string> _explicitInfra = [];

    /// <summary>Names of resources marked as app (compute) resources, before the transitive-dependents rule of <see cref="GetInfrastructureTargets"/>.</summary>
    public IReadOnlyCollection<string> AppResources => _appResources;

    /// <summary>Adds a resource that belongs to the app half of the program (container app, web app, workload, ...). Everything not marked as an app is infrastructure.</summary>
    public void AddAppResource(string name, Dictionary<string, object?> definition)
    {
        Resources[name] = definition;
        _appResources.Add(name);
        _explicitInfra.Remove(name);
        HasApps = true;
    }

    /// <summary>Marks already-added resources as apps.</summary>
    public void MarkAsApps(IEnumerable<string> names)
    {
        foreach (var n in names)
            if (!_explicitInfra.Contains(n)) _appResources.Add(n);
        HasApps = true;
    }

    /// <summary>
    /// Every resource added to the program while the returned scope is open is an app resource, except those added with
    /// <see cref="AddInfraResource"/>. Used by compute environments that emit a whole workload half (e.g. Kubernetes).
    /// </summary>
    public IDisposable BeginAppScope() => new AppScope(this);

    private sealed class AppScope : IDisposable
    {
        private readonly PulumiProgram _program;
        private readonly HashSet<string> _before;

        public AppScope(PulumiProgram program)
        {
            _program = program;
            _before = [.. program.Resources.Keys];
        }

        public void Dispose() => _program.MarkAsApps(_program.Resources.Keys.Where(k => !_before.Contains(k)));
    }

    /// <summary>Adds a resource explicitly marked as infrastructure (the default for anything not added through <see cref="AddAppResource"/>).</summary>
    public void AddInfraResource(string name, string type, Dictionary<string, object?> definition)
    {
        Resources[name] = definition;
        _explicitInfra.Add(name);
        _appResources.Remove(name);
    }

    /// <summary>
    /// The resources a provision pass must create so that every output apps depend on exists before the apps are
    /// generated: all resources except the apps, and except any resource that (transitively) references an app,
    /// since targeting it would drag the app in.
    /// </summary>
    public List<(string Type, string Name)> GetInfrastructureTargets()
    {
        var apps = AppSide();
        return Resources
            .Where(kv => !apps.Contains(kv.Key) && kv.Value is IDictionary<string, object?> d && d.ContainsKey("type"))
            .Select(kv => (Type: (string)((IDictionary<string, object?>)kv.Value!)["type"]!, Name: kv.Key))
            .ToList();
    }

    /// <summary>The apps plus every resource and variable that (transitively, also through a variable) references one.</summary>
    private HashSet<string> AppSide()
    {
        var apps = new HashSet<string>(_appResources);
        Close(apps, Resources, Variables);
        return apps;
    }

    /// <summary>Grows <paramref name="names"/> with every entry of <paramref name="maps"/> that (transitively) references one of them.</summary>
    private static void Close(HashSet<string> names, params Dictionary<string, object?>[] maps)
    {
        var refs = maps.SelectMany(m => m).Select(kv => (Name: kv.Key, Deps: ReferencedNames(kv.Value))).ToList();
        bool changed;
        do
        {
            changed = false;
            foreach (var (name, deps) in refs)
                if (!names.Contains(name) && deps.Overlaps(names)) { names.Add(name); changed = true; }
        } while (changed);
    }

    /// <summary>
    /// The infrastructure resources that are left to the deploy pass because they (transitively) reference an app, e.g.
    /// an API Management backend whose URL is a container app's ingress FQDN, and the policy ordered after that backend.
    /// </summary>
    public IReadOnlyCollection<string> GetDeferredResources()
    {
        var deferred = AppSide();
        deferred.ExceptWith(_appResources);
        deferred.IntersectWith(Resources.Keys);
        return deferred;
    }

    /// <summary>
    /// The program for the provision pass, or null when it is the same as <see cref="ToYaml(string, string)"/>.
    /// <para>
    /// Not targeting a resource is not enough to keep it out of the provision pass: Pulumi YAML still evaluates every
    /// resource of the program, and an app that is skipped (not targeted, not created yet) has no outputs, so a nested
    /// access such as <c>${apiApp.configuration.ingress.fqdn}</c> fails the whole update on older CLI versions with
    /// "receiver must be a list or object, not nil" (3.277.0 treats it as unknown instead). The provision program therefore leaves out the deferred resources
    /// (<see cref="GetDeferredResources"/>) and whatever references them (resources, variables, outputs). The update is
    /// targeted, so resources that are missing from the program are not deleted; the deploy pass runs the full program.
    /// </para>
    /// </summary>
    public string? ToProvisionYaml(string name, string description) => ToProvisionYaml(name, description, OmittedFor(_appResources));

    /// <summary>The resources and variables that (transitively) reference one of <paramref name="missingApps"/>, excluding the apps themselves.</summary>
    private HashSet<string> OmittedFor(IEnumerable<string> missingApps)
    {
        var apps = missingApps.ToHashSet();
        var omitted = new HashSet<string>(apps);
        Close(omitted, Resources, Variables);
        omitted.ExceptWith(apps);
        Close(omitted, Resources, Variables); // an app that reads an omitted resource cannot be evaluated either
        return omitted;
    }

    private string? ToProvisionYaml(string name, string description, HashSet<string> omitted)
    {
        if (omitted.Count == 0) return null;
        Dictionary<string, object?> Keep(Dictionary<string, object?> map, bool byValue = false) => map
            .Where(kv => !omitted.Contains(kv.Key) && !(byValue && ReferencedNames(kv.Value).Overlaps(omitted)))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        return ToYaml(name, description, Keep(Variables), Keep(Resources), Keep(Outputs, byValue: true));
    }

    private bool IsProvider(string resourceName) =>
        StateKey(resourceName)?.StartsWith("pulumi:providers:", StringComparison.Ordinal) == true;

    /// <summary>The state key (<c>type::name</c>) of a resource of this program, or null when it has no type.</summary>
    private string? StateKey(string resourceName) =>
        Resources.TryGetValue(resourceName, out var v) && v is IDictionary<string, object?> d && d.TryGetValue("type", out var t) && t is string type
            ? $"{type}::{resourceName}" : null;

    internal List<(string Type, string Name)> Superseded { get; } = [];

    /// <summary>
    /// Says that a resource of this program now manages the Azure object that a stack made by an earlier version manages with a
    /// resource of this type and name. That one is dropped from the state before the deployment, so that Pulumi doesn't delete
    /// the object after writing it.
    /// </summary>
    public void Supersede(string type, string name) => Superseded.Add((type, name));

    /// <summary>Whether the program declares the resource with this state key (<c>type::name</c>).</summary>
    public bool DeclaresResource(string stateKey) => Resources.Keys.Any(n => StateKey(n) == stateKey);

    /// <summary>
    /// The resources in the stack's state that the program has renamed with an alias: their type, old name and new name.
    /// </summary>
    internal List<(string Type, string OldName, string NewName)> PendingRenames(IReadOnlySet<string> state)
    {
        var renames = new List<(string, string, string)>();
        foreach (var (name, value) in Resources)
        {
            if (value is not IDictionary<string, object?> def || !def.TryGetValue("type", out var t) || t is not string type) continue;
            if (!def.TryGetValue("options", out var o) || o is not IDictionary<string, object?> options
                || !options.TryGetValue("aliases", out var a) || a is not IEnumerable<object?> aliases || state.Contains($"{type}::{name}")) continue;
            foreach (var alias in aliases.OfType<string>())
            {
                // urn:pulumi:<stack>::<project>::<[parent type$]type>::<name>
                if (alias.Split("::", 4) is not ["urn:pulumi:${pulumi.stack}", "${pulumi.project}", var types, var oldName]
                    || types[(types.LastIndexOf('$') + 1)..] != type) continue;
                if (state.Contains($"{type}::{oldName}") && !Resources.ContainsKey(oldName)) renames.Add((type, oldName, name));
            }
        }
        return renames;
    }

    /// <summary>
    /// The resource types of a running workload and what it needs to run. One that is removed from the model is deleted by
    /// the deploy pass, after what stopped reading it is updated.
    /// </summary>
    private static readonly Dictionary<string, string> WorkloadTypes = new()
    {
        ["azure-native:app:ContainerApp"] = "containerAppName",
        ["azure-native:app:Job"] = "jobName",
        ["azure-native:web:WebApp"] = "name",
        ["azure-native:managedidentity:FederatedIdentityCredential"] = "federatedIdentityCredentialResourceName",
        ["kubernetes:apps/v1:Deployment"] = "metadata",
        ["kubernetes:apps/v1:StatefulSet"] = "metadata",
        ["kubernetes:core/v1:ConfigMap"] = "metadata",
        ["kubernetes:core/v1:Secret"] = "metadata",
        ["kubernetes:core/v1:Service"] = "metadata",
        ["kubernetes:core/v1:ServiceAccount"] = "metadata",
        ["kubernetes:core/v1:PersistentVolumeClaim"] = "metadata",
    };

    /// <summary>
    /// The workloads of a stack export that the program no longer declares, as resources for the provision program, by name.
    /// Declared there and not targeted, Pulumi leaves them alone. One that can't safely be written this way is not returned,
    /// so the provision pass deletes it: it depends on something that is removed and is no workload, another resource takes
    /// its place in Azure or in the cluster (or its id in the program), it has a volume that stays, a replacement or rollout
    /// of it failed, or it is on another provider.
    /// </summary>
    internal Dictionary<string, object?> RemovedWorkloads(string stackExportJson)
    {
        if (string.IsNullOrWhiteSpace(stackExportJson)
            || JsonNode.Parse(stackExportJson)?["deployment"]?["resources"] is not JsonArray resources) return [];
        static string? Key(JsonNode? urn) => urn?.GetValue<string>().Split("::", 4) is { Length: 4 } parts
            ? $"{parts[2][(parts[2].LastIndexOf('$') + 1)..]}::{parts[3]}" : null;

        var declared = Resources.Keys.Where(n => StateKey(n) is not null).ToDictionary(n => StateKey(n)!);
        var unusable = resources.Where(r => r?["delete"]?.GetValue<bool>() == true || r?["pendingReplacement"]?.GetValue<bool>() == true
            || r?["initErrors"] is JsonArray { Count: > 0 }).Select(r => Key(r!["urn"])).ToHashSet();
        var existing = resources.Select(r => Key(r?["urn"])).ToHashSet();
        // The physical names the program's resources take: updating or creating one and then deleting the old would delete
        // both. A name the program computes can be any, for a resource that is new to the stack.
        var taken = declared.Select(d => (Type: d.Key.Split("::")[0], New: !existing.Contains(d.Key),
                Name: PhysicalName(d.Key.Split("::")[0], ((IDictionary<string, object?>)Resources[d.Value]!).TryGetValue("properties", out var p) ? p : null)))
            .ToList();
        // What a declared resource is an alias of: it is that one, under a new name.
        var aliased = Resources.Values.SelectMany(v => v is IDictionary<string, object?> d && d.TryGetValue("options", out var o)
                && Normalize(o) is IDictionary<string, object?> options && options.TryGetValue("aliases", out var a)
                && Normalize(a) is IEnumerable<object?> aliases ? aliases : [])
            .Select(a => Normalize(a) switch
            {
                string urn => urn[(urn.LastIndexOf("::", StringComparison.Ordinal) is var i && i < 0 ? 0 : i + 2)..],
                IDictionary<string, object?> map when map.TryGetValue("name", out var n) => n as string,
                _ => null,
            })
            .ToHashSet();
        // Two removed resources of one name would need the same id in the program.
        var shared = resources.Select(r => Key(r?["urn"])).OfType<string>().Where(k => !declared.ContainsKey(k)).Distinct()
            .GroupBy(k => k[(k.IndexOf("::", StringComparison.Ordinal) + 2)..]).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();

        var candidates = new Dictionary<string, (string Name, Dictionary<string, object?> Definition, List<string> Dependencies)>();
        foreach (var r in resources)
        {
            if (Key(r?["urn"]) is not { } key || declared.ContainsKey(key) || unusable.Contains(key)) continue;
            var type = key.Split("::")[0];
            var name = key[(type.Length + 2)..];
            // Resources, variables and config keys share one set of names.
            if (!WorkloadTypes.ContainsKey(type) || Resources.ContainsKey(name) || Variables.ContainsKey(name) || Configuration.ContainsKey(name)
                || shared.Contains(name) || aliased.Contains(name) || r!["inputs"] is not JsonObject inputs) continue;
            // A child of a component goes with its parent.
            if (r["parent"]?.GetValue<string>() is { } parent && !parent.Contains("::pulumi:pulumi:Stack::")) continue;

            var properties = inputs.Where(kv => !kv.Key.StartsWith("__", StringComparison.Ordinal) && kv.Key != "azureApiVersion")
                .Select(kv => (kv.Key, Value: Literal(kv.Value))).Where(kv => kv.Value is not null)
                .ToDictionary(kv => kv.Key, kv => kv.Value);
            var physical = PhysicalName(type, properties);
            if (taken.Any(t => t.Type == type && (t.New && (t.Name is null || physical is null)
                    || physical is not null && string.Equals(t.Name, physical, StringComparison.OrdinalIgnoreCase)))) continue;

            var options = new Dictionary<string, object?>();
            // urn of the provider, followed by its id: ...::pulumi:providers:<package>::<name>::<id>
            if (r["provider"]?.GetValue<string>().Split("::") is { Length: >= 5 } provider)
            {
                var package = type.Split(':')[0];
                var providerName = provider[^2];
                if (providerName.StartsWith("default", StringComparison.Ordinal))
                {
                    if (ProviderVersions.TryGetValue(package, out var version) && providerName != $"default_{version.Replace('.', '_')}") continue;
                }
                else if (DeclaresResource($"pulumi:providers:{package}::{providerName}")) options["provider"] = $"${{{providerName}}}";
                else continue;
            }

            var dependencies = new List<JsonNode?> { r["deletedWith"] };
            dependencies.AddRange(r["dependencies"] as JsonArray ?? []);
            foreach (var property in r["propertyDependencies"] as JsonObject ?? [])
                dependencies.AddRange(property.Value as JsonArray ?? []);
            // A volume that stays can't be used by the old workload and its successor at once.
            if (type is "kubernetes:apps/v1:Deployment" or "kubernetes:apps/v1:StatefulSet"
                && dependencies.Select(Key).Any(d => d is not null && declared.ContainsKey(d) && d.StartsWith("kubernetes:core/v1:PersistentVolumeClaim::", StringComparison.Ordinal))) continue;
            var definition = new Dictionary<string, object?> { ["type"] = type, ["properties"] = properties };
            if (options.Count > 0) definition["options"] = options;
            candidates[key] = (name, definition, dependencies.Select(Key).OfType<string>().Distinct().ToList());
        }

        // Everything one depends on has to be in the provision program too.
        while (candidates.Where(c => c.Value.Dependencies.Any(d => !declared.ContainsKey(d) && !candidates.ContainsKey(d)))
            .Select(c => c.Key).ToList() is { Count: > 0 } incomplete)
            foreach (var key in incomplete) candidates.Remove(key);

        foreach (var (_, definition, dependencies) in candidates.Values)
        {
            if (dependencies.Count == 0) continue;
            if (!definition.TryGetValue("options", out var options)) definition["options"] = options = new Dictionary<string, object?>();
            ((Dictionary<string, object?>)options!)["dependsOn"] = dependencies
                .Select(d => (object?)$"${{{(declared.TryGetValue(d, out var n) ? n : candidates[d].Name)}}}").ToList();
        }
        return candidates.Values.ToDictionary(c => c.Name, c => (object?)c.Definition);
    }

    /// <summary>The name a workload has in Azure or in the cluster; null when the program computes it.</summary>
    private static string? PhysicalName(string type, object? properties)
    {
        if (!WorkloadTypes.TryGetValue(type, out var property) || Normalize(properties) is not IDictionary<string, object?> map
            || !map.TryGetValue(property, out var value)) return null;
        if (property == "metadata")
            value = Normalize(value) is IDictionary<string, object?> metadata && metadata.TryGetValue("name", out var n) ? n : null;
        return value is string name && !name.Contains("${", StringComparison.Ordinal) ? name : null;
    }

    /// <summary>
    /// What the provision pass of a redeploy runs, given the resources already in the stack's state (<c>type::name</c> keys).
    /// <para>
    /// A resource that depends on an app missing from state and is not in state either is left out of the program (the
    /// nil-evaluation problem of <see cref="ToProvisionYaml(string, string)"/>). One that is in state, an app included, stays
    /// in it with its changes ignored, so that it is neither deleted nor changed until the deploy pass. What reads the missing
    /// app is written with the value in <paramref name="state"/>'s inputs, which Pulumi needs when it has to recreate the
    /// resource with something it depends on. Every app-dependent infrastructure resource in the program and every kept one is
    /// targeted.
    /// </para>
    /// <para>
    /// Other apps are not targeted, so that nothing is done to them. Pulumi then keeps their old dependencies and fails unless
    /// the program registers those first, so each is ordered after them. Only an app for which the program no longer allows
    /// that is kept as well, and never one whose replacement or rollout failed (<c>unfinished</c>): targeting it
    /// would retry it before its new image is pushed. Where something such an app depended on now reads it, the reader is
    /// kept without that reference instead.
    /// </para>
    /// <para>
    /// The exception to both is an app with an old copy still to be deleted (<c>undeleted</c>): Pulumi deletes it in this
    /// pass and refuses unless the app is targeted, so it is kept and targeted.
    /// </para>
    /// <para>
    /// Workloads removed from the model (<see cref="RemovedWorkloads"/>) are in the program and not targeted, so that the
    /// deploy pass deletes them after it has updated what read them.
    /// </para>
    /// </summary>
    public ProvisionPlan PlanProvision(string name, string description, IReadOnlySet<string> state) =>
        PlanProvision(name, description, state, []);

    /// <summary>
    /// <see cref="PlanProvision(string, string, IReadOnlySet{string})"/> for a redeploy that also moves the resources of
    /// <see cref="PulumiProviderVersions.OnOtherProviders"/> to their new provider. Those the program declares are written with
    /// their changes ignored and without references to apps that don't exist yet, which a targeted update refuses; the caller
    /// targets them by their URNs. When there are any, there is always a provision program.
    /// </summary>
    internal ProvisionPlan PlanProvision(string name, string description, IReadOnlySet<string> state,
        IReadOnlyCollection<(string Type, string Name, string Urn)> moving, IReadOnlyDictionary<string, JsonObject>? oldInputs = null,
        IReadOnlySet<string>? unfinished = null, IReadOnlyDictionary<string, HashSet<string>>? oldDependencies = null,
        IReadOnlySet<string>? undeleted = null, IReadOnlyDictionary<string, object?>? removed = null)
    {
        removed ??= new Dictionary<string, object?>();
        var declared = moving.Where(m => DeclaresResource($"{m.Type}::{m.Name}")).Select(m => m.Name).ToHashSet();
        var deferred = GetDeferredResources();
        bool InState(string n) => StateKey(n) is { } key && state.Contains(key);
        if (deferred.Count == 0 && declared.Count == 0 && removed.Count == 0 && !_appResources.Any(InState)) return new(null, []);
        // Part of this program only while the provision program is planned and written.
        foreach (var (n, definition) in removed) Resources.Add(n, definition);
        try
        {
            return Plan();
        }
        finally
        {
            foreach (var n in removed.Keys) Resources.Remove(n);
        }

        ProvisionPlan Plan()
        {
            bool Unfinished(string n) => StateKey(n) is { } key && unfinished?.Contains(key) == true;
            // Something it depended on is being removed. Infrastructure written with its old inputs would still point at it.
            var declaredKeys = Resources.Keys.Select(StateKey).ToHashSet();
            bool LosesDependency(string n) => StateKey(n) is { } key && oldDependencies?.GetValueOrDefault(key) is { } old
                && old.Any(d => !d.StartsWith("pulumi:", StringComparison.Ordinal) && !declaredKeys.Contains(d));
            var missingApps = _appResources.Where(a => !InState(a)).ToHashSet();
            // What has no value in this pass (the missing apps and what is left out), and what is left out of the program.
            var absent = new HashSet<string>(missingApps);
            var omitted = new HashSet<string>();
            var entries = Resources.Concat(Variables).Select(kv => (Name: kv.Key, Deps: ReferencedNames(kv.Value))).ToList();
            bool Undeleted(string n) => StateKey(n) is { } key && undeleted?.Contains(key) == true;
            void Omit()
            {
                bool changed;
                do
                {
                    changed = false;
                    foreach (var (n, deps) in entries)
                    {
                        // In the state it stays, unless it is infrastructure that only leaving out (which deletes it until the deploy
                        // pass) works for: an old copy still to be deleted, a failed creation or update, or a lost dependency.
                        var stays = InState(n) && (_appResources.Contains(n) || !Undeleted(n) && !Unfinished(n) && !LosesDependency(n));
                        if (omitted.Contains(n) || stays || !deps.Overlaps(missingApps.Contains(n) ? omitted : absent)) continue;
                        omitted.Add(n);
                        absent.Add(n);
                        changed = true;
                    }
                } while (changed);
            }
            Omit();

            // An app with a failed rollout is not targeted, so it can't be ordered differently. Where something it depended on now
            // reads it, that reader is treated like one of a missing app: kept without the reference until the deploy pass.
            var edges = Resources.Concat(Variables).ToDictionary(kv => kv.Key, kv => ReferencedNames(kv.Value));
            bool FixedOrder(string n) => _appResources.Contains(n) && Unfinished(n) && !Undeleted(n);
            if (oldDependencies is not null)
            {
                int before;
                do
                {
                    before = absent.Count;
                    var fixedOrder = _appResources.Where(a => InState(a) && FixedOrder(a))
                        .ToDictionary(a => a, a => Declared(oldDependencies, StateKey(a)!, omitted.Contains));
                    // One can also be in the way of another, which then comes after what the first depended on.
                    var order = edges.ToDictionary(kv => kv.Key,
                        kv => fixedOrder.TryGetValue(kv.Key, out var old) ? kv.Value.Union(old).ToHashSet() : kv.Value);
                    absent.UnionWith(fixedOrder.Where(a => a.Value.Any(d => Reaches(order, d, a.Key, []))).Select(a => a.Key));
                    if (absent.Count > before) Omit();
                } while (absent.Count > before);
            }

            // A removed workload is only touched when something it depended on is left out: an app with a failed rollout is still
            // there for it to come after.
            var kept = entries.Where(e => InState(e.Name) && !omitted.Contains(e.Name)
                && e.Deps.Overlaps(removed.ContainsKey(e.Name) ? omitted : absent)).Select(e => e.Name).ToList();
            // Apps that are kept only for reading a missing app are not targeted either, so that nothing is done to them now.
            var untargeted = new HashSet<string>();
            if (oldDependencies is not null)
            {
                // 'edges' becomes what the provision program orders by: what a kept resource reads of an absent app is not written.
                var reads = edges.ToDictionary(kv => kv.Key, kv => kv.Value);
                foreach (var k in kept) edges[k] = reads[k].Except(absent).ToHashSet();
                // Those with a failed rollout first: their order is the one that can't change.
                var apps = _appResources.Where(a => InState(a) && !IsProvider(a) && !omitted.Contains(a) && !declared.Contains(a))
                    .OrderByDescending(Unfinished).ToList();
                var impossible = KeepOldDependencies(oldDependencies, omitted, reads, edges, apps, FixedOrder);
                untargeted.UnionWith(kept.Where(k => _appResources.Contains(k) && (Unfinished(k) || !impossible.Contains(k))));
                kept.AddRange(impossible.Where(a => !Unfinished(a)).Except(kept).ToList());
                // A kept resource is written with its old inputs, so it too has to come after what it depended on.
                KeepOldDependencies(oldDependencies, omitted, reads, edges, kept.Where(k => !_appResources.Contains(k)).ToList(), FixedOrder);
            }
            // Pulumi deletes an old copy at the end of the update, and refuses to in a targeted one unless its URN is a target.
            var replaced = _appResources.Where(a => InState(a) && Undeleted(a)).ToList();
            kept.AddRange(replaced.Except(kept).ToList());
            untargeted.ExceptWith(replaced);
            _kept.UnionWith(kept);
            _ignoreChanges.UnionWith(kept);
            _ignoreChanges.UnionWith(declared);
            _absent.UnionWith(absent);
            if (oldInputs is not null) _oldInputs = oldInputs;
            try
            {
                var yaml = ToProvisionYaml(name, description, omitted)
                    ?? (_ignoreChanges.Count > 0 || _oldDependencies.Count > 0 || removed.Count > 0 ? ToYaml(name, description) : null);
                // What is left out although it is in the state has to be targeted too, and so does what is kept, apps included:
                // for an untargeted resource Pulumi takes the old dependencies.
                var targets = deferred.Where(n => !omitted.Contains(n)).Union(omitted.Where(InState)).Union(kept).Except(untargeted)
                    .Where(n => StateKey(n) is not null)
                    .Select(n => ((string)((IDictionary<string, object?>)Resources[n]!)["type"]!, n))
                    .ToList();
                return new(yaml, targets);
            }
            finally
            {
                _ignoreChanges.Clear();
                _absent.Clear();
                _kept.Clear();
                _oldDependencies.Clear();
                _oldInputs = new Dictionary<string, JsonObject>();
            }
        }
    }

    private static bool Reaches(Dictionary<string, HashSet<string>> edges, string from, string to, HashSet<string> seen) =>
        from == to || seen.Add(from) && edges.TryGetValue(from, out var next) && next.Any(n => Reaches(edges, n, to, seen));

    /// <summary>
    /// The resources of this program that the one with <paramref name="key"/> depended on in the state, also through resources
    /// that the program no longer declares, or that are <paramref name="leftOut"/>: Pulumi registers those itself, and then what
    /// they depended on.
    /// </summary>
    private List<string> Declared(IReadOnlyDictionary<string, HashSet<string>> old, string key, Predicate<string>? leftOut = null)
    {
        var names = Resources.Keys.Select(n => (Key: StateKey(n), Name: n)).Where(r => r.Key is not null).ToDictionary(r => r.Key!, r => r.Name);
        var found = new List<string>();
        var seen = new HashSet<string> { key };
        var next = new Stack<string>([key]);
        while (next.TryPop(out var current))
            foreach (var dependency in old.GetValueOrDefault(current) ?? [])
                if (seen.Add(dependency))
                {
                    if (names.TryGetValue(dependency, out var name) && leftOut?.Invoke(name) != true) found.Add(name);
                    else next.Push(dependency);
                }
        return found;
    }

    /// <summary>
    /// Orders each of <paramref name="names"/> after what it depended on in the state: Pulumi keeps
    /// those dependencies and fails with "Duplicate resource URN" or a snapshot integrity error unless it has registered them
    /// first. Returns those for which that is not possible, because what they depended on is left out or now depends on them.
    /// One with a <paramref name="fixedOrder"/> can't be targeted instead, so it still comes after everything that it can.
    /// </summary>
    private List<string> KeepOldDependencies(IReadOnlyDictionary<string, HashSet<string>> old, HashSet<string> omitted,
        Dictionary<string, HashSet<string>> reads, Dictionary<string, HashSet<string>> edges, List<string> names,
        Predicate<string> fixedOrder)
    {
        var impossible = new List<string>();
        foreach (var name in names)
        {
            if (StateKey(name) is not { } key) continue;
            // One that is left out and that the resource reads is no reason to target it.
            var missing = Declared(old, key, n => omitted.Contains(n) && (fixedOrder(name) || reads[name].Contains(n))).Where(n => !edges[name].Contains(n)).ToList();
            if (missing.RemoveAll(n => omitted.Contains(n) || Reaches(edges, n, name, [])) > 0)
            {
                impossible.Add(name);
                if (!fixedOrder(name)) continue;
            }
            foreach (var other in missing) edges[name].Add(other);
            if (missing.Count > 0) _oldDependencies[name] = missing;
        }
        return impossible;
    }

    private object? WithDependencies(string name, object? resource)
    {
        if (!_oldDependencies.TryGetValue(name, out var extra) || Normalize(resource) is not IDictionary<string, object?> map) return resource;
        var options = map.TryGetValue("options", out var o) && Normalize(o) is IDictionary<string, object?> existing
            ? new Dictionary<string, object?>(existing) : [];
        var dependsOn = options.TryGetValue("dependsOn", out var d) && Normalize(d) is IEnumerable<object?> list ? list.ToList() : [];
        dependsOn.AddRange(extra.Select(n => (object?)$"${{{n}}}"));
        options["dependsOn"] = dependsOn;
        return new Dictionary<string, object?>(map) { ["options"] = options };
    }

    /// <summary>
    /// The inputs a kept resource is written with: those of the state, which Pulumi uses if it has to recreate the resource
    /// (ignored changes don't apply then), so that an app does not come back with an image that is not pushed yet. Where the
    /// state has only a secret, the program's value stays. What the provider added to the inputs for itself is left out: a
    /// program that declares <c>azureApiVersion</c> is refused.
    /// </summary>
    private object? OldInputs(object? value, JsonNode? old) => old switch
    {
        null => WithoutAbsent(value, null),
        JsonObject o when o.ContainsKey(SecretMarker) => WithoutAbsent(value, null),
        JsonObject o => o.Where(kv => kv.Key is not ("__defaults" or "azureApiVersion"))
            .ToDictionary(kv => kv.Key, kv => OldInputs(Normalize(value) is IDictionary<string, object?> map && map.TryGetValue(kv.Key, out var item) ? item : null, kv.Value)),
        JsonArray a => a.Select((item, i) => OldInputs(Normalize(value) is IList<object?> list && i < list.Count ? list[i] : null, item)).ToList(),
        _ => Literal(old),
    };

    /// <summary>A resource that is only kept or moved in this pass: its changes ignored, and nothing left that reads an absent app.</summary>
    private object? Moving(string name, object? resource)
    {
        if (Normalize(resource) is not IDictionary<string, object?> map) return resource;
        var result = new Dictionary<string, object?>(map);
        var old = StateKey(name) is { } key ? _oldInputs.GetValueOrDefault(key) : null;
        var keep = _kept.Contains(name) && old is not null;
        var references = keep
            ? ReferencedNames(result).Where(n => Resources.ContainsKey(n) && n != name && !_absent.Contains(n)).ToList() : [];
        if (result.TryGetValue("properties", out var properties))
            result["properties"] = keep ? OldInputs(properties, old) : WithoutAbsent(properties, old);
        var options = result.TryGetValue("options", out var o) && Normalize(o) is IDictionary<string, object?> existing
            ? new Dictionary<string, object?>(existing) : [];
        if (options.TryGetValue("dependsOn", out var d) && Normalize(d) is IEnumerable<object?> dependsOn)
            options["dependsOn"] = dependsOn.Where(x => !ReferencedNames(x).Overlaps(_absent)).ToList();
        // The old inputs refer to nothing, so what the program's values refer to is kept as dependencies.
        if (references.Count > 0)
        {
            var list = options.TryGetValue("dependsOn", out var current) && Normalize(current) is IEnumerable<object?> items ? items.ToList() : [];
            list.AddRange(references.Where(n => !list.Any(x => ReferencedNames(x).Contains(n))).Select(n => (object?)$"${{{n}}}"));
            options["dependsOn"] = list;
        }
        // An empty list would be written as null, and any other option can't read what is absent either. 'parent' and
        // 'provider' stay: without them the resource would be another one.
        foreach (var (option, value) in options.ToList())
            if (option is not ("parent" or "provider")
                && (option == "dependsOn" ? value is List<object?> { Count: 0 } : ReferencedNames(value).Overlaps(_absent)))
                options.Remove(option);
        options["ignoreChanges"] = new List<object?> { "*" };
        result["options"] = options;
        return result;
    }

    /// <summary>
    /// The value with every string and <c>fn::</c> call that reads an absent app replaced by what <paramref name="old"/>, the
    /// input in the state, has in its place, or by null. Changes are ignored, but Pulumi still type-checks and evaluates the
    /// program first, so <c>""</c> or emptied arguments would not do.
    /// </summary>
    private object? WithoutAbsent(object? value, JsonNode? old) => Normalize(value) switch
    {
        string s => ReferencedNames(s).Overlaps(_absent) ? Literal(old) : s,
        IDictionary<string, object?> map when map.Keys.Any(k => k.StartsWith("fn::", StringComparison.Ordinal))
            && ReferencedNames(map).Overlaps(_absent) => Literal(old),
        IDictionary<string, object?> map => map.ToDictionary(kv => kv.Key, kv => WithoutAbsent(kv.Value, (old as JsonObject)?[kv.Key])),
        IList<object?> list => list.Select((item, i) => WithoutAbsent(item, old is JsonArray a && i < a.Count ? a[i] : null)).ToList(),
        var other => other
    };

    /// <summary>The key with which a stack export marks a secret (and an asset).</summary>
    internal const string SecretMarker = "4dabf18193072939515e22adb298388d";

    /// <summary>A value of the state as a literal of the program; null for a secret, which the export only has encrypted.</summary>
    private static object? Literal(JsonNode? node) => node switch
    {
        JsonObject o when o.ContainsKey(SecretMarker) => null,
        // "__defaults" is the provider's own note in the inputs.
        JsonObject o => o.Where(kv => kv.Key != "__defaults").ToDictionary(kv => kv.Key, kv => Literal(kv.Value)),
        JsonArray a => a.Select(Literal).ToList(),
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<long>(out var l) => l,
        JsonValue v when v.TryGetValue<double>(out var d) => d,
        JsonValue v when v.TryGetValue<string>(out var s) => s.Replace("$", "$$"),
        _ => null,
    };

    private static readonly System.Text.RegularExpressions.Regex InterpolationRef =
        new(@"(?<!\$)(?:\$\$)*\$\{\s*([A-Za-z0-9_-]+)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// The <c>${name...}</c> interpolations of resources, variables and outputs that read a name this program doesn't declare,
    /// by the entry that holds them. <c>pulumi</c> is built in.
    /// </summary>
    internal IEnumerable<(string Holder, string Name)> UndeclaredReferences() =>
        from definition in Resources.Concat(Variables).Concat(Outputs)
        from name in ReferencedNames(definition.Value)
        where name != "pulumi" && !Resources.ContainsKey(name) && !Variables.ContainsKey(name) && !Configuration.ContainsKey(name)
        select (definition.Key, name);

    /// <summary>The root names of every <c>${name...}</c> interpolation in a definition.</summary>
    private static HashSet<string> ReferencedNames(object? definition)
    {
        var found = new HashSet<string>();
        void Walk(object? v)
        {
            switch (v)
            {
                case string s:
                    foreach (System.Text.RegularExpressions.Match m in InterpolationRef.Matches(s))
                        found.Add(m.Groups[1].Value);
                    break;
                case IDictionary<string, object?> d:
                    foreach (var x in d.Values) Walk(x);
                    break;
                case System.Collections.IEnumerable e when v is not string:
                    foreach (var x in e) Walk(x);
                    break;
            }
        }
        Walk(definition);
        return found;
    }

    /// <summary>
    /// Replaces every <see cref="PulumiOutputReference"/> assigned as a value anywhere in the program (e.g. through
    /// <c>ConfigureInfrastructure</c>) with the expression behind that output of this program. Outputs of another stack
    /// cannot be expressed in Pulumi YAML and throw.
    /// </summary>
    internal void ResolveOutputReferences(PulumiStackResource stack)
    {
        var resolving = new HashSet<string>();

        object? Resolve(object? value)
        {
            switch (Normalize(value))
            {
                case PulumiOutputReference reference:
                    var output = reference.OutputName;
                    if (reference.Stack != stack)
                        throw new InvalidOperationException(
                            $"Stack '{stack.Name}' uses output '{output}' of stack '{reference.Stack.Name}' as a value in its program (e.g. through ConfigureInfrastructure), " +
                            "which Pulumi YAML cannot express. Put both resources in the same stack, or pass a literal value (for example from AppHost configuration).");
                    if (!Outputs.TryGetValue(output, out var source))
                        throw new InvalidOperationException($"Stack '{stack.Name}' references output '{output}', which its program does not declare.");
                    if (!resolving.Add(output))
                        throw new InvalidOperationException($"Output '{output}' of stack '{stack.Name}' references itself.");
                    var resolved = Resolve(source);
                    resolving.Remove(output);
                    return resolved;
                case IDictionary<string, object?> map:
                    foreach (var key in map.Keys.ToList()) map[key] = Resolve(map[key]);
                    return map;
                case IList<object?> list:
                    // A new list: the original may be a typed array (PulumiOutputReference[]) that cannot hold the result.
                    return list.Select(Resolve).ToList();
                case var other:
                    return other;
            }
        }

        // Not Configuration: config defaults are literals, so a reference there is left for ToYaml to reject.
        foreach (var section in new[] { Outputs, Variables, Resources }.Cast<Dictionary<string, object?>>())
            Resolve(section);
    }

    public string ToYaml(string name, string description) => ToYaml(name, description, Variables, Resources, Outputs);

    private string ToYaml(string name, string description,
        Dictionary<string, object?> variables, Dictionary<string, object?> resources, Dictionary<string, object?> outputs)
    {
        var sb = new StringBuilder();
        sb.Append("name: ").AppendLine(Scalar(name));
        sb.Append("description: ").AppendLine(Scalar(description));
        sb.AppendLine("runtime: yaml");
        foreach (var (section, values) in new[]
        {
            ("config", Configuration), ("variables", PulumiProviderVersions.Pin(variables, ProviderVersions, resources: false)),
            ("resources", PulumiProviderVersions.Pin(resources, ProviderVersions, resources: true)
                .ToDictionary(kv => kv.Key, kv => WithDependencies(kv.Key, _ignoreChanges.Contains(kv.Key) ? Moving(kv.Key, kv.Value) : kv.Value))),
            ("outputs", PulumiProviderVersions.Pin(outputs, ProviderVersions, resources: false)),
        })
        {
            sb.Append(section).Append(':');
            if (values.Count == 0) { sb.AppendLine(" {}"); continue; }
            sb.AppendLine();
            WriteMap(sb, values, 1);
        }
        return sb.ToString();
    }

    private static string Scalar(object? v) => v switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal =>
            Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)!,
        // ToString() of these is the .NET type name, which would only fail at 'pulumi up'.
        IValueProvider or IManifestExpressionProvider => throw new InvalidOperationException(
            $"A {v.GetType().Name}{(v is IManifestExpressionProvider m ? $" ({m.ValueExpression})" : "")} cannot be written to Pulumi.yaml. " +
            "Use a literal value or a \"${resource.property}\" expression (PulumiExpr.Ref)."),
        _ => PulumiYaml.Quote(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? ""),
    };

    private static void WriteMap(StringBuilder sb, IDictionary<string, object?> map, int level)
    {
        var pad = new string(' ', level * 2);
        foreach (var (key, value) in map)
        {
            sb.Append(pad).Append(PulumiYaml.Key(key)).Append(':');
            WriteValue(sb, value, level);
        }
    }

    /// <summary>
    /// Typed collections (<c>List&lt;T&gt;</c>, <c>Dictionary&lt;string, T&gt;</c>) as the untyped ones the program is walked with;
    /// anything else as is.
    /// </summary>
    internal static object? Normalize(object? value) => value switch
    {
        IDictionary<string, object?> or IList<object?> => value,
        System.Collections.IDictionary d => d.Keys.Cast<object>().ToDictionary(k => k.ToString()!, k => (object?)d[k]),
        System.Collections.IList l => l.Cast<object?>().ToList(),
        _ => value,
    };

    private static void WriteValue(StringBuilder sb, object? value, int level)
    {
        switch (Normalize(value))
        {
            case IDictionary<string, object?> { Count: 0 }:
                sb.AppendLine(" {}");
                break;
            case IDictionary<string, object?> map:
                sb.AppendLine();
                WriteMap(sb, map, level + 1);
                break;
            case IList<object?> { Count: 0 }:
                sb.AppendLine(" []");
                break;
            case IList<object?> list:
                sb.AppendLine();
                foreach (var item in list)
                {
                    sb.Append(new string(' ', (level + 1) * 2)).Append('-');
                    WriteValue(sb, item, level + 1);
                }
                break;
            case var other:
                sb.Append(' ').AppendLine(Scalar(other));
                break;
        }
    }
}

/// <summary>The program a provision pass runs (null: the full program) and the app-dependent resources it must also target.</summary>
public sealed record ProvisionPlan(string? ProvisionYaml, List<(string Type, string Name)> ExtraTargets);
