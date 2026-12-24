namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>
/// Shared azure-native building blocks for contributors: the Pulumi equivalent of the shared
/// provisioning context (subscription / location / resource group) and role-assignment helpers
/// in Aspire.Hosting.Azure. Every returned string is a Pulumi YAML interpolation reference.
/// </summary>
public static class PulumiAzureProgramExtensions
{
    /// <summary>Converts an Aspire resource name (my-res) to a Pulumi YAML identifier (myRes).</summary>
    public static string ToPulumiId(string name) => string.Concat(
        name.Split(['-', '_', '.', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select((p, i) => i == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..]));

    /// <summary>Declares the shared 'location' config value (default 'eastus'); returns the reference to use for resources.</summary>
    public static string AddLocation(this PulumiProgram program, string? location = null, string defaultLocation = "eastus")
    {
        program.Configuration.TryAdd("location", new Dictionary<string, object?> { ["type"] = "string", ["default"] = defaultLocation });
        return location ?? "${location}";
    }

    /// <summary>Adds the azure-native client config lookup (subscription / tenant / object id) once; idempotent.</summary>
    public static void AddClientConfig(this PulumiProgram program)
    {
        program.Variables.TryAdd("clientConfig", new Dictionary<string, object?>
        {
            ["fn::invoke"] = new Dictionary<string, object?>
            {
                ["function"] = "azure-native:authorization:getClientConfig",
                ["arguments"] = new Dictionary<string, object?>(),
            },
        });
    }

    public const string SubscriptionId = "${clientConfig.subscriptionId}";
    public const string TenantId = "${clientConfig.tenantId}";
    public const string CurrentPrincipalObjectId = "${clientConfig.objectId}";

    /// <summary>Adds a user-assigned managed identity; returns the resource id (e.g. 'myIdentity') usable as <c>${id.principalId}</c>.</summary>
    public static void AddUserAssignedIdentity(this PulumiProgram program, string id, string resourceGroup, string location, string? name = null)
    {
        var properties = new Dictionary<string, object?> { ["resourceGroupName"] = resourceGroup, ["location"] = location };
        if (name is not null) properties["resourceName"] = AzureNaming.ValidateOverride(AzureNameKind.UserAssignedIdentity, name);
        program.AddInfraResource(id, "azure-native:managedidentity:UserAssignedIdentity", new()
        {
            ["type"] = "azure-native:managedidentity:UserAssignedIdentity",
            ["properties"] = properties,
        });
    }

    /// <summary>
    /// Assigns a built-in role. <paramref name="principalId"/> and <paramref name="scope"/> are Pulumi references
    /// (e.g. <c>${identity.principalId}</c>, <c>${registry.id}</c>); returns the assignment's resource name for dependsOn.
    /// </summary>
    public static string AddRoleAssignment(this PulumiProgram program, string name, string principalId, string roleDefinitionId,
        string scope, string? principalType = "ServicePrincipal")
    {
        program.AddClientConfig();
        var properties = new Dictionary<string, object?>
        {
            ["principalId"] = principalId,
            ["roleDefinitionId"] = $"/subscriptions/{SubscriptionId}/providers/Microsoft.Authorization/roleDefinitions/{roleDefinitionId}",
            ["scope"] = scope,
        };
        if (principalType is not null) properties["principalType"] = principalType;
        program.AddInfraResource(name, "azure-native:authorization:RoleAssignment", new()
        {
            ["type"] = "azure-native:authorization:RoleAssignment",
            ["properties"] = properties,
        });
        return name;
    }

    /// <summary>
    /// Assigns a role to the principal that runs the deployment. It can be a user or, in CI, a service principal or managed identity,
    /// so no principal type is given and Azure looks it up.
    /// </summary>
    public static string AddDeployerRoleAssignment(this PulumiProgram program, string name, string roleDefinitionId, string scope) =>
        program.AddRoleAssignment(name, CurrentPrincipalObjectId, roleDefinitionId, scope, principalType: null);

    /// <summary>
    /// Adds an RBAC-enabled Key Vault (the shared secret store Aspire provisions for secret outputs). When <paramref name="name"/> is given (see <see cref="AzureNaming"/> / <c>NameFor</c>) it is validated and written as <c>vaultName</c>; otherwise the provider auto-names the vault.
    /// </summary>
    public static void AddKeyVault(this PulumiProgram program, string id, string resourceGroup, string location, string sku = "standard", string? name = null)
    {
        program.AddClientConfig();
        var properties = new Dictionary<string, object?>
        {
            ["resourceGroupName"] = resourceGroup,
            ["location"] = location,
            ["properties"] = new Dictionary<string, object?>
            {
                ["tenantId"] = TenantId,
                ["sku"] = new Dictionary<string, object?> { ["family"] = "A", ["name"] = sku },
                ["enableRbacAuthorization"] = true,
            },
        };
        if (name is not null) properties["vaultName"] = AzureNaming.ValidateOverride(AzureNameKind.KeyVault, name);
        program.AddInfraResource(id, "azure-native:keyvault:Vault", new()
        {
            ["type"] = "azure-native:keyvault:Vault",
            ["properties"] = properties,
        });
    }

    /// <summary>
    /// Adds a secret to a Key Vault; returns the secret's resource name. The value is marked secret (<c>fn::secret</c>), so
    /// Pulumi encrypts it in the stack's state even when it is composed from plain values, such as the result of a
    /// <c>list...Keys</c> function. In a vault this program creates, the secret is deleted with the vault: deleting it
    /// on its own goes to the vault's data plane, which the deploying principal may have no role on or network path to.
    /// </summary>
    public static string AddKeyVaultSecret(this PulumiProgram program, string name, string vaultId, string resourceGroup, string secretName, string value)
    {
        program.AddInfraResource(name, "azure-native:keyvault:Secret", new()
        {
            ["type"] = "azure-native:keyvault:Secret",
            ["properties"] = new Dictionary<string, object?>
            {
                ["resourceGroupName"] = resourceGroup,
                ["vaultName"] = $"${{{vaultId}.name}}",
                ["secretName"] = AzureNaming.ValidateOverride(AzureNameKind.KeyVaultSecret, secretName, nameof(secretName)),
                ["properties"] = new Dictionary<string, object?>
                {
                    ["value"] = new Dictionary<string, object?> { ["fn::secret"] = value },
                },
            },
        });

        // Once every resource is in, since the vault may be added after the secret that goes into it.
        program.OnCompleted(() =>
        {
            if (!program.Resources.TryGetValue(vaultId, out var vault)
                || vault is not Dictionary<string, object?> definition || definition["type"] is not "azure-native:keyvault:Vault"
                || !program.Resources.TryGetValue(name, out var added) || added is not Dictionary<string, object?> secret) return;
            if (!secret.TryGetValue("options", out var options))
                secret["options"] = options = new Dictionary<string, object?>();
            ((Dictionary<string, object?>)options!)["deletedWith"] = $"${{{vaultId}}}";
        });
        return name;
    }
}
