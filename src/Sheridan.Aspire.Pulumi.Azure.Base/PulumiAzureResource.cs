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
/// output references, and (by default) its own resource group.
/// </summary>
public abstract class PulumiAzureResource(string name) : Resource(name), IPulumiAzureNamed
{
    private PulumiStackResource? _namingStack;

    public IDictionary<(AzureNameKind Kind, string? Suffix), string> NameOverrides { get; } = new AzureNameOverrides();

    public PulumiStackResource? Stack { get; set; }

    public string? Location { get; set; }

    /// <summary>The name of an existing resource group to use instead of creating one (see <c>AsExisting</c>-style reuse).</summary>
    public string? ExistingResourceGroup { get; set; }

    // Set when AsExisting named the group: the existing resource is there, whatever group WithResourceGroup gave.
    private bool _existingGroupNamed;

    /// <summary>
    /// For <c>AsExisting</c> / <c>PublishAsExisting</c> with a resource group: that group is where the resource is, so it wins
    /// over <c>WithResourceGroup</c>, in either order.
    /// </summary>
    public void UseResourceGroupOfExisting(string resourceGroupName)
    {
        ArgumentException.ThrowIfNullOrEmpty(resourceGroupName);
        ExistingResourceGroup = resourceGroupName;
        _existingGroupNamed = true;
    }

    private PulumiAzureResourceGroupResource? EffectiveResourceGroup => _existingGroupNamed ? null : ResourceGroup;

    /// <summary>A Pulumi-provisioned resource group (see <see cref="PulumiAzureExtensions.WithResourceGroup{T}"/>) to use instead of creating one.</summary>
    public PulumiAzureResourceGroupResource? ResourceGroup { get; set; }

    /// <summary>True when a resource group was configured explicitly (<c>WithResourceGroup</c> or <c>WithExistingResourceGroup</c>) rather than being created for this resource.</summary>
    protected bool HasConfiguredResourceGroup => ResourceGroup is not null || ExistingResourceGroup is not null;

    /// <summary>
    /// For an <c>AsExisting</c> resource: throws unless its resource group was given or configured, so it is never looked up in
    /// the empty resource group that would otherwise be created for it.
    /// </summary>
    protected void RequireExistingResourceGroup(string kind)
    {
        if (!HasConfiguredResourceGroup)
            throw new InvalidOperationException(
                $"'{Name}' is an existing {kind} but no resource group is known. Pass resourceGroupName to AsExisting/PublishAsExisting, or call WithExistingResourceGroup/WithResourceGroup.");
    }

    /// <summary>
    /// Pulumi reference to (or the name of) the resource group this resource is placed in: the one it creates, the Pulumi-provisioned
    /// one of <c>WithResourceGroup</c>, or the existing one of <c>WithExistingResourceGroup</c>. Only valid within the resource's stack.
    /// </summary>
    public string ResourceGroupNameExpression => EffectiveResourceGroup?.NameExpression ?? ExistingResourceGroup ?? $"${{{Id}Rg.name}}";

    /// <summary>The Azure resource id of the group of <see cref="ResourceGroupNameExpression"/>. The program needs <c>AddClientConfig</c>.</summary>
    public string ResourceGroupIdExpression =>
        EffectiveResourceGroup is { } group ? $"${{{group.Id}.id}}"
        : ExistingResourceGroup is { } existing ? $"/subscriptions/{PulumiAzureProgramExtensions.SubscriptionId}/resourceGroups/{existing}"
        : $"${{{Id}Rg.id}}";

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
        string rg;
        if (EffectiveResourceGroup is { } group)
        {
            var stack = ResolveStack(context);
            if (context.Model.FindPulumiStack(group) != stack)
                throw new InvalidOperationException(
                    $"'{Name}' and its resource group '{group.Name}' must be bound to the same Pulumi stack (call WithPulumiStack on both).");
            rg = group.NameExpression;
        }
        else if (ExistingResourceGroup is not null) rg = ExistingResourceGroup;
        else rg = program.AddResourceGroup(Id, location,
            // Without a suffix it means the resource's own group too.
            this.ExplicitName(AzureNameKind.ResourceGroup, "rg") ?? this.ExplicitName(AzureNameKind.ResourceGroup, null) ?? NameFor(AzureNameKind.ResourceGroup, "rg"));

        await ContributeResourcesAsync(program, context, rg, location);
        this.ThrowIfNameOverrideIsUnused();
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
