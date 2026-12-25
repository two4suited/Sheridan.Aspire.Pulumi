using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Network;

namespace Sheridan.Aspire.Pulumi.Azure.KeyVault;

/// <summary>
/// An Azure Key Vault provisioned by Pulumi (azure-native): an RBAC-enabled standard vault, its secrets, and role
/// assignments for the identities of compute environments hosting resources that reference it. Pulumi counterpart of
/// the official <c>AzureKeyVaultResource</c>; the vault URI is the connection string.
/// </summary>
public sealed class PulumiAzureKeyVaultResource(string name) : PulumiAzureResource(name), IResourceWithConnectionString, IPulumiPrivateEndpointTarget, IPulumiExistingResource, IPulumiRunAsExistingResource
{
    string IPulumiRunAsExistingResource.RunAsExistingDomain => "vault.azure.net";

    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingVaultName = name;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    string IPulumiAzureResourceWithId.IdExpression => ExistingVaultName is null ? $"${{{Id}.id}}" : $"${{{Id}Existing.id}}";
    string IPulumiPrivateEndpointTarget.PrivateLinkGroupId => "vault";
    string IPulumiPrivateEndpointTarget.PrivateDnsZoneName => "privatelink.vaultcore.azure.net";
    /// <summary>Roles granted by default to the identity of anything that references the vault (same default as the official integration).</summary>
    internal static readonly AzureKeyVaultRole[] DefaultRoles = [AzureKeyVaultRole.KeyVaultAdministrator];

    /// <summary>Name of an existing vault (set by PublishAsExisting); when set, nothing is created for the vault itself.</summary>
    public string? ExistingVaultName { get; internal set; }

    internal List<PulumiAzureKeyVaultSecretResource> Secrets { get; } = [];

    /// <summary>Roles granted to the deploying principal (so Pulumi can write secrets under RBAC authorization).</summary>
    internal List<AzureKeyVaultRole> DeployerRoles { get; } = [];

    /// <summary>Output reference to the vault URI (https://name.vault.azure.net/).</summary>
    public PulumiOutputReference VaultUri => Output("VaultUri");

    public PulumiOutputReference NameOutputReference => Output("Name");

    public ReferenceExpression ConnectionStringExpression => RunAsExistingHost is { } host
        ? ReferenceExpression.Create($"https://{host}/")
        : ReferenceExpression.Create($"{VaultUri}");

    /// <summary>The URI of a secret: with its version for one the stack writes (<c>AddSecret</c>), of the latest version for any other secret of the vault.</summary>
    internal ReferenceExpression SecretUri(string secretName) =>
        RunAsExistingHost is null
        && Secrets.FirstOrDefault(s => string.Equals(s.Name, secretName, StringComparison.OrdinalIgnoreCase)) is { } secret // names ignore case in Key Vault
            ? ReferenceExpression.Create($"{Output($"Secret{PulumiAzureProgramExtensions.ToPulumiId(secret.Name)}Uri")}")
            : ReferenceExpression.Create($"{ConnectionStringExpression}secrets/{secretName}");

    protected override async Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
        // Pulumi identifier of the vault (created) or of the lookup variable (existing); both expose name/id.
        string vault;
        if (ExistingVaultName is { } existing)
        {
            RequireExistingResourceGroup("key vault");
            vault = $"{Id}Existing";
            program.Variables[vault] = new Dictionary<string, object?>
            {
                ["fn::invoke"] = new Dictionary<string, object?>
                {
                    ["function"] = "azure-native:keyvault:getVault",
                    ["arguments"] = new Dictionary<string, object?> { ["resourceGroupName"] = resourceGroup, ["vaultName"] = existing },
                },
            };
        }
        else
        {
            vault = Id;
            program.AddKeyVault(Id, resourceGroup, location, name: NameFor(AzureNameKind.KeyVault));
            ((Dictionary<string, object?>)((Dictionary<string, object?>)program.Resources[Id]!)["properties"]!)["tags"] =
                new Dictionary<string, object?> { ["aspire-resource-name"] = Name };
            var hasPrivateEndpoint = context.Model.HasPrivateEndpoint(this);
            if (IsSecuredByPerimeter || hasPrivateEndpoint)
                ((Dictionary<string, object?>)((Dictionary<string, object?>)((Dictionary<string, object?>)program.Resources[Id]!)["properties"]!)["properties"]!)
                    ["publicNetworkAccess"] = IsSecuredByPerimeter ? "SecuredByPerimeter" : "Disabled";
        }

        program.Outputs[$"{Id}VaultUri"] = $"${{{vault}.properties.vaultUri}}";
        program.Outputs[$"{Id}Name"] = $"${{{vault}.name}}";
        program.Outputs[$"{Id}Id"] = $"${{{vault}.id}}";

        var scope = $"${{{vault}.id}}";

        // Deployer roles come first so the secrets (written with the deploying principal's credentials) can depend on them.
        var deployerAssignments = new List<object?>();
        foreach (var role in DeployerRoles.Distinct())
        {
            var assignment = program.AddDeployerRoleAssignment($"{Id}Deployer{role}",
                AzureKeyVaultRoles.RoleDefinitionId(role), scope);
            deployerAssignments.Add($"${{{assignment}}}");
        }

        foreach (var secret in Secrets)
        {
            var secretId = $"{Id}Secret{PulumiAzureProgramExtensions.ToPulumiId(secret.Name)}";
            // As upstream, the parameter's value goes to the vault; the config entry is only for a parameter without one. The key is claimed
            // either way, so that two parameters sharing it fail no matter which of them has a value here.
            if (secret.Parameter is { } owner) program.ClaimConfigurationKey(secret.ConfigKey, owner);
            string value;
            if (await ReadParameterAsync(secret.Parameter, context).ConfigureAwait(false) is { } parameterValue)
                value = program.AddSecretValue($"{secretId}Value", parameterValue);
            else
            {
                Provisioning.PulumiProgramExtensions.AddParameter(program, secret.ConfigKey, secret: true, owner: secret.Parameter);
                value = $"${{{secret.ConfigKey}}}";
            }
            program.AddKeyVaultSecret(secretId, vault, resourceGroup, secret.Name, value);
            if (deployerAssignments.Count > 0)
                ((Dictionary<string, object?>)program.Resources[secretId]!)["options"] =
                    new Dictionary<string, object?> { ["dependsOn"] = deployerAssignments };
            program.Outputs[$"{secretId}Uri"] = $"${{{secretId}.properties.secretUri}}";
        }

        AddComputeRoleAssignments(program, context, scope);
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
    }

    /// <summary>Grants each compute environment's shared identity (for apps referencing the vault) its roles on the vault.</summary>
    private void AddComputeRoleAssignments(PulumiProgram program, PipelineStepContext ctx, string scope)
    {
        var grants = new Dictionary<IPulumiManagedIdentityResource, HashSet<AzureKeyVaultRole>>();
        foreach (var consumer in ctx.Model.GetComputeResources())
        {
            var custom = consumer.Annotations.OfType<AzureKeyVaultRoleAnnotation>().Where(a => a.Vault == this).ToList();
            // Explicit WithRoleAssignments applies on its own (as upstream); the default roles need a reference.
            if (custom.Count == 0 && !consumer.Annotations.OfType<ResourceRelationshipAnnotation>().Any(a => a.Resource == this)) continue;
            IEnumerable<AzureKeyVaultRole> roles = custom.Count > 0 ? custom.SelectMany(a => a.Roles) : DefaultRoles;
            foreach (var env in consumer.GetManagedIdentities(this))
            {
                if (!grants.TryGetValue(env, out var set)) grants[env] = set = [];
                set.UnionWith(roles);
            }
        }

        foreach (var (env, roles) in grants)
        {
            var envId = PulumiAzureProgramExtensions.ToPulumiId(env.Name);
            foreach (var role in roles)
                program.AddRoleAssignment($"{Id}{envId}{role}", env.PrincipalIdExpression,
                    AzureKeyVaultRoles.RoleDefinitionId(role), scope);
        }
    }
}

/// <summary>A secret in a <see cref="PulumiAzureKeyVaultResource"/>; the value is its parameter's, or a Pulumi config entry's when the parameter has none.</summary>
public sealed class PulumiAzureKeyVaultSecretResource(string name, string configKey)
{
    public string Name { get; } = name;

    /// <summary>Pulumi config key (secret) that holds the value when the parameter has none.</summary>
    internal string ConfigKey { get; } = configKey;
    internal ParameterResource? Parameter { get; init; }
}

/// <summary>The URI of a secret of a <see cref="PulumiAzureKeyVaultResource"/>, from <c>GetSecret</c>.</summary>
public sealed class PulumiAzureKeyVaultSecretReference : IValueProvider, IManifestExpressionProvider, IValueWithReferences
{
    internal PulumiAzureKeyVaultSecretReference(PulumiAzureKeyVaultResource vault, string secretName) => (Vault, SecretName) = (vault, secretName);

    /// <summary>The vault that holds the secret.</summary>
    public PulumiAzureKeyVaultResource Vault { get; }

    /// <summary>The name of the secret in the vault.</summary>
    public string SecretName { get; }

    public string ValueExpression => Vault.SecretUri(SecretName).ValueExpression;

    /// <summary>Relates the app that uses the secret to the vault, which is what grants it roles.</summary>
    IEnumerable<object> IValueWithReferences.References => [Vault];

    public ValueTask<string?> GetValueAsync(CancellationToken cancellationToken = default) => Vault.SecretUri(SecretName).GetValueAsync(cancellationToken);
}

/// <summary>Roles the annotated resource's identity should get on a vault (replaces the default).</summary>
internal sealed class AzureKeyVaultRoleAnnotation(PulumiAzureKeyVaultResource vault, AzureKeyVaultRole[] roles) : IPulumiStackDependencyAnnotation
{
    IResource IPulumiStackDependencyAnnotation.Dependency => Vault;

    public PulumiAzureKeyVaultResource Vault { get; } = vault;
    public AzureKeyVaultRole[] Roles { get; } = roles;
}
