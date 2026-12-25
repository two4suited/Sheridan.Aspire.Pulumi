using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Provisioning;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>
/// Azure resources written in the AppHost with <c>AddPulumiInfrastructure</c> (mirrors what <c>AddAzureInfrastructure</c> returns).
/// Has the resource group, location, names and stack binding of every <see cref="PulumiAzureResource"/>.
/// </summary>
public sealed class PulumiAzureInfrastructureResource : PulumiAzureResource
{
    private readonly Action<PulumiAzureResourceInfrastructure> _configure;
    private readonly HashSet<string> _requested = new(StringComparer.Ordinal);

    internal PulumiAzureInfrastructureResource(string name, Action<PulumiAzureResourceInfrastructure> configure) : base(name) =>
        _configure = configure;

    /// <summary>The output <paramref name="name"/> declared with <see cref="PulumiAzureResourceInfrastructure.AddOutput(string, object?)"/>.</summary>
    public PulumiOutputReference GetOutput(string name)
    {
        ValidateOutputName(name);
        lock (_requested) _requested.Add(name);
        return Output(OutputSuffix(name));
    }

    // The separator keeps the outputs of 'a' and 'ab' apart: a Pulumi id has no underscore.
    private static string OutputSuffix(string name) => $"_{name}";

    internal string StackOutputName(string name)
    {
        ValidateOutputName(name);
        return Id + OutputSuffix(name);
    }

    private static void ValidateOutputName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            throw new ArgumentException($"'{name}' is not a valid output name: use letters, digits and underscores.", nameof(name));
    }

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
        var infra = new PulumiAzureResourceInfrastructure(program, this, context, resourceGroup, location);
        _configure(infra);
        using (program.BeginReplacing())
            foreach (var annotation in Annotations.OfType<PulumiInfrastructureCallbackAnnotation>().ToList())
                annotation.Callback(infra);

        // Once every contributor has run, since one of them can be what asks for an output.
        program.OnCompleted(() => ThrowIfRequestedOutputIsMissing(program));
        return Task.CompletedTask;
    }

    internal Task<string?> ReadAsync(ParameterResource parameter, PipelineStepContext context) => ReadParameterAsync(parameter, context);

    private void ThrowIfRequestedOutputIsMissing(PulumiProgram program)
    {
        List<string> missing;
        lock (_requested) missing = [.. _requested.Where(n => !program.Outputs.ContainsKey(StackOutputName(n))).Order()];
        if (missing.Count == 0) return;
        var declared = program.Outputs.Keys.Where(k => k.StartsWith($"{Id}_", StringComparison.Ordinal))
            .Select(k => $"'{k[(Id.Length + 1)..]}'").Order().ToList();
        throw new InvalidOperationException(
            $"GetOutput asks '{Name}' for {string.Join(", ", missing.Select(n => $"'{n}'"))}, which it does not declare with infra.AddOutput. " +
            (declared.Count == 0 ? "It declares no outputs." : $"It declares: {string.Join(", ", declared)}."));
    }
}

/// <summary>
/// The object handed to <c>AddPulumiInfrastructure</c> (mirrors <c>AzureResourceInfrastructure</c>): a
/// <see cref="PulumiInfrastructure"/> with the resource group, location and names of the Aspire resource.
/// </summary>
/// <remarks>
/// <para>
/// The callbacks run every time the stack's program is generated, which is more than once in a deployment: they must add the same
/// things each time and have no side effects.
/// </para>
/// <para>
/// Resource ids (the first argument of <see cref="AddResource"/>) are shared by the whole stack program. Start them with
/// <c>AspireResource.Id</c> in a callback that several resources use.
/// </para>
/// </remarks>
public sealed class PulumiAzureResourceInfrastructure : PulumiInfrastructure
{
    private readonly PipelineStepContext _context;
    private readonly HashSet<string> _outputs = new(StringComparer.Ordinal);

    internal PulumiAzureResourceInfrastructure(PulumiProgram program, PulumiAzureInfrastructureResource resource, PipelineStepContext context,
        string resourceGroup, string location)
        : base(program) => (AspireResource, _context, ResourceGroupName, Location) = (resource, context, resourceGroup, location);

    /// <summary>The Aspire resource the infrastructure belongs to.</summary>
    public PulumiAzureInfrastructureResource AspireResource { get; }

    /// <summary>The name of the resource group, or the Pulumi reference to it.</summary>
    public string ResourceGroupName { get; }

    /// <summary>The <c>WithLocation</c> region, or the Pulumi reference to the stack's <c>location</c> config value.</summary>
    public string Location { get; }

    /// <summary>
    /// The Azure name for a resource of <paramref name="kind"/>: the <c>WithAzureName</c> override, or one composed from the app,
    /// Aspire resource and stack names.
    /// </summary>
    public string NameFor(AzureNameKind kind, string? suffix = null) => AspireResource.NameFor(kind, suffix);

    /// <summary>Adds a resource and returns it for further configuration. Throws when the id is in use.</summary>
    /// <param name="id">The name of the resource in the Pulumi program, which all resources of the stack share.</param>
    /// <param name="type">
    /// The full type token, <c>package:module:Type</c>, as Pulumi records it: <c>azure-native:maps:Account</c>, or
    /// <c>random:index/randomPassword:RandomPassword</c> for other providers, whose short form would not match the targets of a deployment.
    /// </param>
    public override PulumiResourceNode AddResource(string id, string type)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentException.ThrowIfNullOrEmpty(type);
        if (type.Split(':').Length != 3)
            throw new ArgumentException(
                $"'{AspireResource.Name}' adds '{id}' with the type '{type}', which is not a full type token (package:module:Type). " +
                "Write it as Pulumi records it, e.g. 'random:index/randomPassword:RandomPassword' rather than 'random:RandomPassword'.", nameof(type));
        if (Program.Resources.ContainsKey(id))
            throw new InvalidOperationException(
                $"'{AspireResource.Name}' can't add the resource '{id}': {Program.Resources.Describe(id)} already has that id, which all resources " +
                "of the stack share. Start the id with infra.AspireResource.Id, or use GetResource to change the existing one.");
        return base.AddResource(id, type);
    }

    /// <summary>
    /// The value of an Aspire parameter, to use as a property value (the equivalent of <c>AsProvisioningParameter</c>). A secret is
    /// stored as encrypted stack config and not written to the program. A parameter without a value becomes a config entry named
    /// after it, which the stack has to set.
    /// </summary>
    public string AddParameter(IResourceBuilder<ParameterResource> parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        var resource = parameter.Resource;
        var key = PulumiAzureProgramExtensions.ToPulumiId(resource.Name);
        // The callback is synchronous; publish pipeline steps have no synchronization context to deadlock on.
        var value = AspireResource.ReadAsync(resource, _context).GetAwaiter().GetResult();
        if (value is not null)
            return resource.Secret ? Program.AddSecretValue(key, value) : PulumiExpr.Literal(value);
        Provisioning.PulumiProgramExtensions.AddParameter(Program, key, secret: resource.Secret, owner: resource);
        return PulumiExpr.Ref(key);
    }

    /// <summary>
    /// <see cref="AddResource"/> with <c>resourceGroupName</c> set and, unless <paramref name="regional"/> is
    /// false, <c>location</c> and the <c>aspire-resource-name</c> tag. Pass false for a child resource, which has neither.
    /// </summary>
    public PulumiResourceNode AddResourceInGroup(string id, string type, bool regional = true)
    {
        var node = AddResource(id, type).Set("resourceGroupName", ResourceGroupName);
        if (regional)
            node.Set("location", Location).Set("tags", new Dictionary<string, object?> { ["aspire-resource-name"] = AspireResource.Name });
        return node;
    }

    /// <summary>
    /// Declares an output, which <c>GetOutput(name)</c> reads. In the stack it is named <c>{resource id}_{name}</c>. Throws when the
    /// name is already declared.
    /// </summary>
    public override void AddOutput(string name, object? value)
    {
        var output = AspireResource.StackOutputName(name);
        if (!_outputs.Add(output))
            throw new InvalidOperationException(
                $"'{AspireResource.Name}' declares the output '{name}' twice. Use another name, or set infra.Program.Outputs[\"{output}\"] to change it.");
        Program.Outputs[output] = value;
    }

    /// <summary>Declares an output that Pulumi stores encrypted when <paramref name="secret"/> is true.</summary>
    public void AddOutput(string name, object? value, bool secret) => AddOutput(name, secret ? PulumiExpr.Secret(value) : value);
}
