using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.Logging;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>
/// A resource whose Azure infrastructure is provisioned by a Pulumi stack (the equivalent of Aspire's
/// AzureProvisioningResource). Other Azure integrations derive from <see cref="PulumiAzureResource"/>.
/// </summary>
public interface IPulumiAzureResource : IPulumiStackBound
{
    new PulumiStackResource? Stack { get; set; }

    /// <summary>Azure region; when null the stack's 'location' config value is used.</summary>
    string? Location { get; set; }
}

/// <summary>
/// Base class for Pulumi-provisioned Azure resources: owns the stack binding, location override, Pulumi id and
/// output references, and the resource group it is placed in.
/// </summary>
public abstract class PulumiAzureResource(string name) : Resource(name), IPulumiAzureNamed
{
    private PulumiStackResource? _namingStack;

    public IDictionary<(AzureNameKind Kind, string? Suffix), string> NameOverrides { get; } = new AzureNameOverrides();

    public PulumiStackResource? Stack { get; set; }

    public string? Location { get; set; }

    /// <summary>The host name given to <c>RunAsExisting</c>; null outside run mode or without it.</summary>
    public ReferenceExpression? RunAsExistingHost { get; set; }

    /// <summary>The resource group named by <c>AsExisting</c> / <c>PublishAsExisting</c>: the existing resource is there, not in <see cref="ResourceGroup"/>.</summary>
    public string? ExistingResourceGroup { get; private set; }

    /// <summary>
    /// For <c>AsExisting</c> / <c>PublishAsExisting</c> with a resource group: that group is where the resource is, so it is used
    /// instead of <see cref="ResourceGroup"/>.
    /// </summary>
    public void UseResourceGroupOfExisting(string resourceGroupName)
    {
        ArgumentException.ThrowIfNullOrEmpty(resourceGroupName);
        ExistingResourceGroup = resourceGroupName;
    }

    /// <summary>The resource group given to <c>AddPulumiX</c>.</summary>
    public PulumiAzureResourceGroupResource? ResourceGroup { get; set; }

    private PulumiAzureResourceGroupResource RequiredResourceGroup => ResourceGroup
        ?? throw new InvalidOperationException($"'{Name}' has no resource group. Add it with AddPulumiAzureResource, or set ResourceGroup.");

    /// <summary>
    /// Pulumi reference to (or the name of) the resource group this resource is placed in: the one of <see cref="ResourceGroup"/>,
    /// or the one named by <c>AsExisting</c>. Only valid within the resource's stack.
    /// </summary>
    public string ResourceGroupNameExpression => ExistingResourceGroup ?? RequiredResourceGroup.NameExpression;

    /// <summary>The Azure resource id of the group of <see cref="ResourceGroupNameExpression"/>. The program needs <c>AddClientConfig</c>.</summary>
    public string ResourceGroupIdExpression =>
        ExistingResourceGroup is { } existing ? PulumiAzureResourceGroupResource.ExistingId(existing) : RequiredResourceGroup.IdExpression;

    /// <summary>True when the group of an existing resource is known: <c>AsExisting</c> named it, or <see cref="ResourceGroup"/> is existing.</summary>
    protected bool HasConfiguredResourceGroup => ExistingResourceGroup is not null || ResourceGroup?.ExistingResourceGroupName is not null;

    /// <summary>
    /// For an <c>AsExisting</c> resource: throws unless its resource group is known, so it is never looked up in a group that
    /// Pulumi is about to create.
    /// </summary>
    protected void RequireExistingResourceGroup(string kind)
    {
        if (!HasConfiguredResourceGroup)
            throw new InvalidOperationException(
                $"'{Name}' is an existing {kind} but no resource group is known. Pass resourceGroupName to AsExisting/PublishAsExisting, or add it with a resource group that is AsExisting.");
    }

    /// <summary>True when the resource is in a network security perimeter in Enforced mode.</summary>
    protected bool IsSecuredByPerimeter => Annotations.OfType<PulumiNetworkSecurityPerimeterEnforcedAnnotation>().Any();

    /// <summary>Pulumi YAML identifier derived from the resource name.</summary>
    public string Id => PulumiAzureProgramExtensions.ToPulumiId(Name);

    protected PulumiStackResource ResolveStack(PipelineStepContext ctx) =>
        ctx.Model.FindPulumiStack(this)
        ?? throw new InvalidOperationException($"Add a Pulumi stack with AddPulumiStack() (and bind '{Name}' with WithPulumiStack) to provision it.");

    /// <summary>Reference to a stack output named <c>{Id}{suffix}</c>, resolved lazily from the bound stack.</summary>
    protected PulumiOutputReference Output(PulumiStackResource stack, string suffix) => new(stack, $"{Id}{suffix}");

    /// <summary>Reference to a stack output named <c>{Id}{suffix}</c>; the stack is looked up when the reference is used.</summary>
    protected PulumiOutputReference Output(string suffix) => new(this, $"{Id}{suffix}");

    /// <summary>
    /// The Azure name for a resource of <paramref name="kind"/> belonging to this Aspire resource: an explicit override
    /// (<see cref="PulumiAzureExtensions.WithAzureName{T}"/>) or one composed from the stack's project name, this resource's
    /// name, the stack name and <paramref name="suffix"/>. Valid while the program is generated, or once the resource is bound with WithPulumiStack.
    /// </summary>
    public string NameFor(AzureNameKind kind, string? suffix = null) => this.NameFor(NamingStack(), kind, suffix);

    /// <summary>
    /// Like <see cref="NameFor(AzureNameKind, string?)"/> but built from another Aspire resource's name (for Azure resources that
    /// belong to a compute resource deployed by this environment, such as its web app or Front Door endpoint). Overrides do not apply.
    /// </summary>
    public string NameForChild(AzureNameKind kind, string childResourceName, string? suffix = null)
    {
        var stack = NamingStack();
        return AzureNaming.Compose(kind, stack.ProjectName, childResourceName, stack.StackName, suffix, stack.UniqueNameSeed);
    }

    private PulumiStackResource NamingStack() => _namingStack ?? Stack ?? throw new InvalidOperationException(
        $"NameFor can only be used once '{Name}' is bound to a Pulumi stack (WithPulumiStack) or while its program is generated.");

    public async Task ContributeAsync(PulumiProgram program, PipelineStepContext context)
    {
        _namingStack = ResolveStack(context);
        var location = program.AddLocation(Location);
        if (ExistingResourceGroup is null)
        {
            var group = RequiredResourceGroup;
            // An existing group is only a name, so every stack can use it.
            if (group.ExistingResourceGroupName is null && context.Model.FindPulumiStack(group) != _namingStack)
                throw new InvalidOperationException(
                    $"'{Name}' and its resource group '{group.Name}' must be bound to the same Pulumi stack (call WithPulumiStack on both).");
        }
        var rg = ResourceGroupNameExpression;
        await DeclareExistingParametersAsync(program, context, this).ConfigureAwait(false);
        if (ExistingResourceGroup is null)
            await DeclareExistingParametersAsync(program, context, RequiredResourceGroup).ConfigureAwait(false);

        await ContributeResourcesAsync(program, context, rg, location);
        this.ThrowIfNameOverrideIsUnused();
    }

    private async Task DeclareExistingParametersAsync(PulumiProgram program, PipelineStepContext context, IResource resource)
    {
        foreach (var parameter in resource.ExistingParameters())
        {
            var key = PulumiAzureProgramExtensions.ToPulumiId(parameter.Name);
            var value = await ReadParameterAsync(parameter, context).ConfigureAwait(false);
            if (parameter.Secret && value is not null)
                // Kept out of Pulumi.yaml: passed as a secret config value, under a variable with the parameter's key.
                program.Variables[key] = program.AddSecretValue(key, value);
            else
            {
                program.ClaimConfigurationKey(key, parameter);
                var entry = new Dictionary<string, object?> { ["type"] = "string" };
                if (value is not null) entry["default"] = value;
                if (parameter.Secret) entry["secret"] = true;
                program.Configuration[key] = entry;
            }
        }
    }

    /// <summary>
    /// Looks an existing resource up under <paramref name="key"/>, so <c>${key.id}</c>, <c>${key.name}</c> and the other properties
    /// resolve as for a created one. Throws unless its resource group is known.
    /// </summary>
    protected void AddExistingLookup(PulumiProgram program, string key, string function, string kind, Dictionary<string, object?> arguments)
    {
        RequireExistingResourceGroup(kind);
        program.Variables[key] = new Dictionary<string, object?>
        {
            ["fn::invoke"] = new Dictionary<string, object?> { ["function"] = function, ["arguments"] = arguments },
        };
    }

    /// <summary>The value of a parameter, or null when it has none and has to come from the stack's config.</summary>
    protected async Task<string?> ReadParameterAsync(ParameterResource? parameter, PipelineStepContext context)
    {
        if (parameter is null) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timeout.CancelAfter(PulumiDeferral.ValueTimeout);
        try
        {
            if (await parameter.GetValueAsync(timeout.Token).ConfigureAwait(false) is { Length: > 0 } value) return value;
        }
        catch (Exception e) when (e is not OperationCanceledException || !context.CancellationToken.IsCancellationRequested)
        {
            // No value: the caller declares the config entry.
        }
        context.Logger.LogInformation("Parameter '{Parameter}' of '{Resource}' has no value; Pulumi reads the config entry '{Key}' of the stack instead.",
            parameter.Name, Name, PulumiAzureProgramExtensions.ToPulumiId(parameter.Name));
        return null;
    }

    /// <summary>Adds this resource's own azure-native resources and outputs. <paramref name="resourceGroup"/> and <paramref name="location"/> are Pulumi references.</summary>
    protected abstract Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location);
}
