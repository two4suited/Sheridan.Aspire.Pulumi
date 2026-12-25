using Sheridan.Aspire.Pulumi;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Provisioning;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>Shared <c>WithX</c> ergonomics for every Pulumi-provisioned Azure resource.</summary>
public static class PulumiAzureExtensions
{
    /// <summary>Overrides the Azure region (otherwise the stack's 'location' config value is used).</summary>
    public static IResourceBuilder<T> WithLocation<T>(this IResourceBuilder<T> builder, string location)
        where T : IPulumiAzureResource
    {
        builder.Resource.Location = location;
        return builder;
    }

    /// <summary>Binds the resource to a Pulumi stack (required once the model has more than one stack; with a single stack, unbound resources belong to it).</summary>
    public static IResourceBuilder<T> WithPulumiStack<T>(this IResourceBuilder<T> builder, IResourceBuilder<PulumiStackResource> stack)
        where T : IPulumiAzureResource
    {
        builder.Resource.Stack = stack.Resource;
        return builder;
    }

    /// <summary>
    /// Adds a resource that Pulumi provisions in <paramref name="resourceGroup"/>. Every <c>AddPulumiX</c> of an Azure resource
    /// uses it; call it for a <see cref="PulumiAzureResource"/> of your own.
    /// </summary>
    public static IResourceBuilder<T> AddPulumiAzureResource<T>(
        this IDistributedApplicationBuilder builder, T resource, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup)
        where T : PulumiAzureResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(resourceGroup);
        resource.ResourceGroup = resourceGroup.Resource;
        return builder.AddResource(resource);
    }

    /// <summary>
    /// Takes a compute environment out of the model under <c>aspire run</c>, as the official integrations do: with a second one
    /// there, Aspire stops the AppHost from starting. It is still bound to the model's only stack, so that reading one of its
    /// outputs gives the usual message.
    /// </summary>
    public static IResourceBuilder<T> ExcludeFromRunModel<T>(this IResourceBuilder<T> builder)
        where T : PulumiAzureResource, IComputeEnvironmentResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        var app = builder.ApplicationBuilder;
        if (!app.ExecutionContext.IsRunMode) return builder;
        app.Resources.Remove(builder.Resource);
        app.Eventing.Subscribe<BeforeStartEvent>((e, _) =>
        {
            var stacks = e.Model.Resources.OfType<PulumiStackResource>().Take(2).ToList();
            if (stacks.Count == 1) builder.Resource.Stack ??= stacks[0];
            return Task.CompletedTask;
        });
        return builder;
    }

    /// <summary>
    /// Moves the resource into another resource group. For a resource that was not added with a group of its own: a private DNS
    /// zone, private endpoint or implicit network security group, which are placed in their virtual network's group.
    /// </summary>
    public static IResourceBuilder<T> WithResourceGroup<T>(this IResourceBuilder<T> builder, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup)
        where T : PulumiAzureResource
    {
        ArgumentNullException.ThrowIfNull(resourceGroup);
        builder.Resource.ResourceGroup = resourceGroup.Resource;
        return builder;
    }

    /// <summary>
    /// Pins the Azure name of one of the resource's Azure resources instead of composing it from the app, resource and stack names.
    /// The name is validated against the type's naming rules immediately and throws an <see cref="ArgumentException"/> if invalid.
    /// <paramref name="suffix"/> selects among several resources of the same kind (e.g. "kv"); null targets the primary one, a resource group's name is pinned on the group.
    /// Generation fails when nothing uses the name, and lists the kinds and suffixes that the resource supports.
    /// </summary>
    public static IResourceBuilder<T> WithAzureName<T>(this IResourceBuilder<T> builder, AzureNameKind kind, string name, string? suffix = null)
        where T : IPulumiAzureNamed
    {
        builder.Resource.NameOverrides[(kind, suffix)] = AzureNaming.ValidateOverride(kind, name);
        return builder;
    }

    /// <summary>
    /// Adds an Azure resource group that Pulumi provisions. Every Azure resource is placed in one, given to its <c>AddPulumiX</c>.
    /// Use <see cref="AsExisting(IResourceBuilder{PulumiAzureResourceGroupResource}, string)"/> for a group that already exists.
    /// </summary>
    public static IResourceBuilder<PulumiAzureResourceGroupResource> AddPulumiAzureResourceGroup(
        this IDistributedApplicationBuilder builder, string name) =>
        builder.AddResource(new PulumiAzureResourceGroupResource(name)).ExcludeFromManifest().HideInRunMode();

    /// <summary>
    /// Uses an existing resource group instead of creating one: nothing is provisioned for it, so it is never changed or deleted.
    /// Mirrors <c>PublishAsExisting</c>.
    /// </summary>
    public static IResourceBuilder<PulumiAzureResourceGroupResource> PublishAsExisting(
        this IResourceBuilder<PulumiAzureResourceGroupResource> builder, string resourceGroupName)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Resource.ResetExisting();
        builder.Resource.ExistingResourceGroupName = AzureNaming.ValidateOverride(AzureNameKind.ResourceGroup, resourceGroupName, nameof(resourceGroupName));
        return builder;
    }

    /// <summary>Alias of <see cref="PublishAsExisting(IResourceBuilder{PulumiAzureResourceGroupResource}, string)"/> (a group has no local run mode).</summary>
    public static IResourceBuilder<PulumiAzureResourceGroupResource> AsExisting(
        this IResourceBuilder<PulumiAzureResourceGroupResource> builder, string resourceGroupName) =>
        builder.PublishAsExisting(resourceGroupName);

    /// <summary>
    /// Like <see cref="PublishAsExisting(IResourceBuilder{PulumiAzureResourceGroupResource}, string)"/> with the name supplied by a
    /// parameter, read from the stack config entry named after it.
    /// </summary>
    public static IResourceBuilder<PulumiAzureResourceGroupResource> PublishAsExisting(
        this IResourceBuilder<PulumiAzureResourceGroupResource> builder, IResourceBuilder<ParameterResource> nameParameter)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(nameParameter);
        builder.Resource.ResetExisting();
        builder.Resource.ExistingResourceGroupName = builder.Resource.UseExistingParameter(nameParameter.Resource);
        return builder;
    }

    /// <summary>Alias of <see cref="PublishAsExisting(IResourceBuilder{PulumiAzureResourceGroupResource}, IResourceBuilder{ParameterResource})"/>.</summary>
    public static IResourceBuilder<PulumiAzureResourceGroupResource> AsExisting(
        this IResourceBuilder<PulumiAzureResourceGroupResource> builder, IResourceBuilder<ParameterResource> nameParameter) =>
        builder.PublishAsExisting(nameParameter);

    /// <summary>
    /// Adds Azure resources that have no integration package of their own (the equivalent of <c>AddAzureInfrastructure</c>).
    /// <paramref name="configure"/> runs when the stack's program is generated and adds any Pulumi resources and outputs;
    /// read an output with <see cref="GetOutput"/>. <c>ConfigureInfrastructure</c> callbacks run after it.
    /// </summary>
    /// <remarks>
    /// The program is generated more than once in a deployment, so <paramref name="configure"/> must add the same things each time
    /// and have no side effects.
    /// </remarks>
    public static IResourceBuilder<PulumiAzureInfrastructureResource> AddPulumiInfrastructure(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup,
        Action<PulumiAzureResourceInfrastructure> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(configure);
        return builder.AddPulumiAzureResource(new PulumiAzureInfrastructureResource(name, configure), resourceGroup)
            .ExcludeFromManifest().HideInRunMode();
    }

    /// <summary>
    /// Customizes the resources of <see cref="AddPulumiInfrastructure"/>, after its callback and in registration order. Like that
    /// callback, <paramref name="configure"/> runs every time the program is generated.
    /// </summary>
    public static IResourceBuilder<PulumiAzureInfrastructureResource> ConfigureInfrastructure(
        this IResourceBuilder<PulumiAzureInfrastructureResource> builder, Action<PulumiAzureResourceInfrastructure> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return PulumiInfrastructureExtensions.ConfigureInfrastructure(builder, infra => configure((PulumiAzureResourceInfrastructure)infra));
    }

    /// <summary>
    /// The output <paramref name="name"/> that the infrastructure declares with <c>infra.AddOutput</c>, e.g. for
    /// <c>WithEnvironment</c>. Generating the program fails when no such output is declared.
    /// </summary>
    public static PulumiOutputReference GetOutput(this IResourceBuilder<PulumiAzureInfrastructureResource> builder, string name)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.Resource.GetOutput(name);
    }

    /// <summary>Adds a user-assigned managed identity provisioned by Pulumi (the equivalent of AddAzureUserAssignedIdentity).</summary>
    public static IResourceBuilder<PulumiAzureUserAssignedIdentityResource> AddPulumiAzureUserAssignedIdentity(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup) =>
        builder.AddPulumiAzureResource(new PulumiAzureUserAssignedIdentityResource(name), resourceGroup).ExcludeFromManifest().HideInRunMode();

    /// <summary>
    /// Adds a federated identity credential to the identity, so a workload outside Azure (GitHub Actions, Azure DevOps, another
    /// cluster) can sign in as it (the equivalent of Aspire's <c>WithFederatedCredential</c>). Several credentials are created one
    /// after another, because Azure rejects concurrent writes under one identity.
    /// </summary>
    /// <param name="builder">The identity.</param>
    /// <param name="name">The Azure name of the credential.</param>
    /// <param name="issuer">The issuer URL of the external identity provider.</param>
    /// <param name="subject">The subject claim of the external workload.</param>
    /// <param name="audience">The audience accepted in the external token; when null, the token-exchange audience of the Azure cloud.</param>
    public static IResourceBuilder<PulumiAzureUserAssignedIdentityResource> WithFederatedCredential(
        this IResourceBuilder<PulumiAzureUserAssignedIdentityResource> builder, string name,
        string issuer, string subject, string? audience = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(issuer);
        ArgumentException.ThrowIfNullOrEmpty(subject);
        return builder.AddFederatedCredential(name, issuer, subject, audience);
    }

    /// <inheritdoc cref="WithFederatedCredential(IResourceBuilder{PulumiAzureUserAssignedIdentityResource}, string, string, string, string?)"/>
    public static IResourceBuilder<PulumiAzureUserAssignedIdentityResource> WithFederatedCredential(
        this IResourceBuilder<PulumiAzureUserAssignedIdentityResource> builder, string name,
        ReferenceExpression issuer, ReferenceExpression subject, string? audience = null)
    {
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentNullException.ThrowIfNull(subject);
        return builder.AddFederatedCredential(name, issuer, subject, audience);
    }

    /// <inheritdoc cref="WithFederatedCredential(IResourceBuilder{PulumiAzureUserAssignedIdentityResource}, string, string, string, string?)"/>
    public static IResourceBuilder<PulumiAzureUserAssignedIdentityResource> WithFederatedCredential(
        this IResourceBuilder<PulumiAzureUserAssignedIdentityResource> builder, string name,
        IResourceBuilder<ParameterResource> issuer, IResourceBuilder<ParameterResource> subject, string? audience = null)
    {
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentNullException.ThrowIfNull(subject);
        return builder.AddFederatedCredential(name, issuer.Resource, subject.Resource, audience);
    }

    private static IResourceBuilder<PulumiAzureUserAssignedIdentityResource> AddFederatedCredential(
        this IResourceBuilder<PulumiAzureUserAssignedIdentityResource> builder, string name, object issuer, object subject, string? audience)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (audience is not null) ArgumentException.ThrowIfNullOrEmpty(audience);
        AzureNaming.ValidateOverride(AzureNameKind.FederatedIdentityCredential, name);
        var credentials = builder.Resource.FederatedCredentials;
        if (credentials.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"'{builder.Resource.Name}' already has a federated credential named '{name}'.");
        credentials.Add(new FederatedCredential(name, issuer, subject, audience));
        return builder;
    }
}
