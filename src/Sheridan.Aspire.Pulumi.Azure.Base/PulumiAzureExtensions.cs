using Sheridan.Aspire.Pulumi;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;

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

    /// <summary>Places the resource in an existing resource group instead of creating one.</summary>
    public static IResourceBuilder<T> WithExistingResourceGroup<T>(this IResourceBuilder<T> builder, string resourceGroupName)
        where T : PulumiAzureResource
    {
        builder.Resource.ExistingResourceGroup = resourceGroupName;
        return builder;
    }

    /// <summary>Places the resource in a Pulumi-provisioned resource group (see <see cref="AddPulumiAzureResourceGroup"/>) instead of creating its own.</summary>
    public static IResourceBuilder<T> WithResourceGroup<T>(this IResourceBuilder<T> builder, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup)
        where T : PulumiAzureResource
    {
        builder.Resource.ResourceGroup = resourceGroup.Resource;
        return builder;
    }

    /// <summary>
    /// Pins the Azure name of one of the resource's Azure resources instead of composing it from the app, resource and stack names.
    /// The name is validated against the type's naming rules immediately and throws an <see cref="ArgumentException"/> if invalid.
    /// <paramref name="suffix"/> selects among several resources of the same kind (e.g. "kv"); null targets the primary one, and for <see cref="AzureNameKind.ResourceGroup"/> the resource's own group.
    /// Generation fails when nothing uses the name, and lists the kinds and suffixes that the resource supports.
    /// </summary>
    public static IResourceBuilder<T> WithAzureName<T>(this IResourceBuilder<T> builder, AzureNameKind kind, string name, string? suffix = null)
        where T : IPulumiAzureNamed
    {
        builder.Resource.NameOverrides[(kind, suffix)] = AzureNaming.ValidateOverride(kind, name);
        return builder;
    }

    /// <summary>Adds a standalone Azure resource group provisioned by Pulumi, for grouping several resources together with <see cref="WithResourceGroup{T}"/>.</summary>
    public static IResourceBuilder<PulumiAzureResourceGroupResource> AddPulumiAzureResourceGroup(
        this IDistributedApplicationBuilder builder, string name) =>
        builder.AddResource(new PulumiAzureResourceGroupResource(name)).ExcludeFromManifest().HideInRunMode();

    /// <summary>Adds a user-assigned managed identity provisioned by Pulumi (the equivalent of AddAzureUserAssignedIdentity).</summary>
    public static IResourceBuilder<PulumiAzureUserAssignedIdentityResource> AddPulumiAzureUserAssignedIdentity(
        this IDistributedApplicationBuilder builder, string name) =>
        builder.AddResource(new PulumiAzureUserAssignedIdentityResource(name)).ExcludeFromManifest().HideInRunMode();

    /// <summary>
    /// Uses an existing identity instead of creating one: it is looked up by name and resource group, and never changed or deleted.
    /// Federated credentials are still added to it. Mirrors <c>PublishAsExisting</c>.
    /// </summary>
    /// <param name="builder">The identity.</param>
    /// <param name="existingResourceName">Name of the existing identity.</param>
    /// <param name="resourceGroupName">Its resource group; when omitted, the one configured for this resource (<c>WithResourceGroup</c>/<c>WithExistingResourceGroup</c>).</param>
    public static IResourceBuilder<PulumiAzureUserAssignedIdentityResource> PublishAsExisting(
        this IResourceBuilder<PulumiAzureUserAssignedIdentityResource> builder, string existingResourceName, string? resourceGroupName = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(existingResourceName);
        if (resourceGroupName is not null) ArgumentException.ThrowIfNullOrEmpty(resourceGroupName);
        builder.Resource.ExistingIdentityName = existingResourceName;
        builder.Resource.ExistingIdentityResourceGroup = resourceGroupName;
        // Also marks a resource group as configured, so none is created just for the lookup.
        if (resourceGroupName is not null) builder.Resource.UseResourceGroupOfExisting(resourceGroupName);
        return builder;
    }

    /// <summary>Alias of <see cref="PublishAsExisting"/> (the identity has no local run mode). Mirrors <c>AsExisting</c>.</summary>
    public static IResourceBuilder<PulumiAzureUserAssignedIdentityResource> AsExisting(
        this IResourceBuilder<PulumiAzureUserAssignedIdentityResource> builder, string existingResourceName, string? resourceGroupName = null) =>
        builder.PublishAsExisting(existingResourceName, resourceGroupName);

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
