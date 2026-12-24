using System.Text.RegularExpressions;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Aspire.Hosting;

/// <summary>Pulumi counterparts of the extension methods in the official <c>Aspire.Hosting.Azure.KeyVault</c> package.</summary>
public static partial class PulumiAzureKeyVaultResourceExtensions
{
    [GeneratedRegex("^[a-zA-Z0-9-]{1,127}$")]
    private static partial Regex SecretNameRegex();

    /// <summary>Adds an Azure Key Vault that the Pulumi stack provisions. Mirrors <c>AddAzureKeyVault</c>; the vault URI is the connection string.</summary>
    public static IResourceBuilder<Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource> AddPulumiAzureKeyVault(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        return builder.AddPulumiAzureResource(new Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource(name), resourceGroup).ExcludeFromManifest();
    }

    /// <summary>
    /// Uses an existing vault instead of creating one (nothing is provisioned for the vault itself, but secrets and role
    /// assignments are still applied to it). Mirrors <c>PublishAsExisting</c>.
    /// </summary>
    /// <remarks>A null <paramref name="resourceGroupName"/> means the group given when the resource was added.</remarks>
    public static IResourceBuilder<Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource> PublishAsExisting(
        this IResourceBuilder<Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource> builder, string existingResourceName, string? resourceGroupName)
    {
        ArgumentException.ThrowIfNullOrEmpty(existingResourceName);
        if (resourceGroupName is not null) ArgumentException.ThrowIfNullOrEmpty(resourceGroupName);
        builder.Resource.ExistingVaultName = existingResourceName;
        if (resourceGroupName is not null) builder.Resource.UseResourceGroupOfExisting(resourceGroupName);
        return builder;
    }

    /// <summary>Alias of <see cref="PublishAsExisting"/> (this resource has no local run mode). Mirrors <c>AsExisting</c>.</summary>
    public static IResourceBuilder<Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource> AsExisting(
        this IResourceBuilder<Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource> builder, string existingResourceName, string? resourceGroupName) =>
        builder.PublishAsExisting(existingResourceName, resourceGroupName);

    /// <summary>
    /// Adds a secret whose value comes from a parameter, passed to Pulumi as encrypted stack config. For a parameter without a value,
    /// Pulumi reads the secret config entry named after it (set it in the ESC environment or with <c>WithConfig</c> on the stack).
    /// </summary>
    public static IResourceBuilder<Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource> AddSecret(
        this IResourceBuilder<Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource> builder, string name, IResourceBuilder<ParameterResource> parameterResource)
    {
        ArgumentNullException.ThrowIfNull(parameterResource);
        return builder.AddSecret(name, parameterResource.Resource);
    }

    /// <inheritdoc cref="AddSecret(IResourceBuilder{Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource}, string, IResourceBuilder{ParameterResource})"/>
    public static IResourceBuilder<Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource> AddSecret(
        this IResourceBuilder<Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource> builder, string name, ParameterResource parameterResource)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(parameterResource);
        ValidateSecretName(name);
        if (builder.Resource.Secrets.Any(s => s.Name == name))
            throw new ArgumentException($"A secret named '{name}' was already added to '{builder.Resource.Name}'.", nameof(name));
        // Key Vault ignores case, and the Pulumi id leaves out hyphens ("api-key" and "apiKey" are both apiKey).
        if (builder.Resource.Secrets.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                || PulumiAzureProgramExtensions.ToPulumiId(s.Name) == PulumiAzureProgramExtensions.ToPulumiId(name)) is { } similar)
            throw new ArgumentException($"The secret '{name}' of '{builder.Resource.Name}' can't be told apart from its secret '{similar.Name}': Key Vault ignores case, and the Pulumi id leaves out hyphens.", nameof(name));
        builder.Resource.Secrets.Add(new Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultSecretResource(name, PulumiAzureProgramExtensions.ToPulumiId(parameterResource.Name)) { Parameter = parameterResource });
        return builder;
    }

    /// <summary>
    /// Gets a reference to a secret's URI, usable with <c>WithEnvironment</c>: <c>https://vault/secrets/name/version</c> for a secret added
    /// with <c>AddSecret</c>, <c>https://vault/secrets/name</c> (the latest version) for one that is already in the vault. The app
    /// that uses it gets the same roles on the vault as with <c>WithReference</c>. Unlike the official integration this is the URI, not a Key Vault secret reference resolved by the platform.
    /// </summary>
    public static Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultSecretReference GetSecret(
        this IResourceBuilder<Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource> builder, string secretName)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ValidateSecretName(secretName);
        return new Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultSecretReference(builder.Resource, secretName);
    }

    /// <summary>
    /// Replaces the default role assignment (Key Vault Administrator) for the compute environment identity hosting
    /// <paramref name="builder"/> with the given roles on the vault. Mirrors <c>WithRoleAssignments</c>.
    /// </summary>
    public static IResourceBuilder<T> WithRoleAssignments<T>(
        this IResourceBuilder<T> builder, IResourceBuilder<Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource> target,
        params Sheridan.Aspire.Pulumi.Azure.KeyVault.AzureKeyVaultRole[] roles)
        where T : IResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(roles);
        foreach (var role in roles)
        {
            if (!Enum.IsDefined(role)) throw new ArgumentException($"'{role}' is not a valid Key Vault role.", nameof(roles));
        }
        return builder.WithAnnotation(new Sheridan.Aspire.Pulumi.Azure.KeyVault.AzureKeyVaultRoleAnnotation(target.Resource, roles));
    }

    /// <summary>
    /// Grants the principal running the Pulumi deployment roles on the vault (e.g. Secrets Officer), so Pulumi can write
    /// secrets to the RBAC-authorized vault; secrets are created after the assignment. Pulumi-specific (no official equivalent).
    /// </summary>
    public static IResourceBuilder<Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource> WithDeployerRoleAssignments(
        this IResourceBuilder<Sheridan.Aspire.Pulumi.Azure.KeyVault.PulumiAzureKeyVaultResource> builder,
        params Sheridan.Aspire.Pulumi.Azure.KeyVault.AzureKeyVaultRole[] roles)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(roles);
        builder.Resource.DeployerRoles.AddRange(roles);
        return builder;
    }

    private static void ValidateSecretName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!SecretNameRegex().IsMatch(name))
            throw new ArgumentException("Secret names must be 1-127 characters of letters, digits and hyphens.", nameof(name));
    }
}
