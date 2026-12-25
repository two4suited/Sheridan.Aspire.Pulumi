using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>A user-assigned managed identity provisioned by Pulumi (mirrors Aspire's AzureUserAssignedIdentityResource).</summary>
public sealed class PulumiAzureUserAssignedIdentityResource(string name) : PulumiAzureResource(name), IPulumiManagedIdentityResource, IPulumiExistingResource
{
    // Looked up by name and resource group; federated credentials are still added to it.
    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingIdentityName = name;
        ExistingIdentityResourceGroup = resourceGroupName;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    string IPulumiManagedIdentityResource.PrincipalIdExpression => $"${{{Id}.principalId}}";

    string? IPulumiManagedIdentityResource.PrincipalNameExpression => $"${{{Id}.name}}";

    string? IPulumiManagedIdentityResource.ClientIdExpression => $"${{{Id}.clientId}}";

    /// <summary>Name of an existing identity (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, the identity is looked up and not created.</summary>
    public string? ExistingIdentityName { get; internal set; }

    /// <summary>Resource group of the existing identity; null means the resource group configured for this resource.</summary>
    public string? ExistingIdentityResourceGroup { get; internal set; }

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
        if (ExistingIdentityName is { } existingName)
        {
            if (ExistingIdentityResourceGroup is null && !HasConfiguredResourceGroup)
                throw new InvalidOperationException(
                    $"'{Name}' is an existing user-assigned identity but no resource group is known. Pass resourceGroupName to AsExisting/PublishAsExisting, or add it with a resource group that is AsExisting.");
            resourceGroup = ExistingIdentityResourceGroup ?? resourceGroup;
            // The lookup shares the identity's id, so ${id}.id / .clientId / .principalId / .name resolve as for a created identity.
            program.Variables[Id] = new Dictionary<string, object?>
            {
                ["fn::invoke"] = new Dictionary<string, object?>
                {
                    ["function"] = "azure-native:managedidentity:getUserAssignedIdentity",
                    ["arguments"] = new Dictionary<string, object?> { ["resourceGroupName"] = resourceGroup, ["resourceName"] = existingName },
                },
            };
        }
        else
            program.AddUserAssignedIdentity(Id, resourceGroup, location, NameFor(AzureNameKind.UserAssignedIdentity));
        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";
        program.Outputs[$"{Id}ClientId"] = $"${{{Id}.clientId}}";
        program.Outputs[$"{Id}PrincipalId"] = $"${{{Id}.principalId}}";
        program.Outputs[$"{Id}PrincipalName"] = $"${{{Id}.name}}";
        program.Outputs[$"{Id}ResourceGroup"] = resourceGroup;
        return AddFederatedCredentialsAsync(program, context, resourceGroup);
    }

    internal List<FederatedCredential> FederatedCredentials { get; } = [];

    private async Task AddFederatedCredentialsAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup)
    {
        var stack = ResolveStack(context);
        string? previous = null;
        foreach (var credential in FederatedCredentials)
        {
            var key = $"{Id}Fic_{credential.Name}";
            var properties = new Dictionary<string, object?>
            {
                ["resourceGroupName"] = resourceGroup,
                ["resourceName"] = $"${{{Id}.name}}",
                ["federatedIdentityCredentialResourceName"] = credential.Name,
                ["audiences"] = new List<object?> { Escape(credential.Audience ?? DefaultAudience(stack, credential.Name)) },
            };
            var resolver = new FederatedCredentialValueResolver(this, credential.Name, stack, program, context.CancellationToken);
            foreach (var (property, value) in new[] { ("issuer", credential.Issuer), ("subject", credential.Subject) })
            {
                // An output of this stack may be declared by a contributor that has not run yet.
                if (resolver.ReadsOwnOutput(value))
                    // What a ConfigureInfrastructure callback set in the meantime stays.
                    program.OnCompleted(() =>
                    {
                        if (!properties.ContainsKey(property))
                            properties[property] = resolver.ResolveAsync(value).GetAwaiter().GetResult();
                    });
                else
                    properties[property] = await resolver.ResolveAsync(value).ConfigureAwait(false);
            }
            var definition = new Dictionary<string, object?>
            {
                ["type"] = "azure-native:managedidentity:FederatedIdentityCredential",
                ["properties"] = properties,
            };
            // Azure rejects concurrent writes to one identity's credentials, so chain them.
            if (previous is not null)
                definition["options"] = new Dictionary<string, object?> { ["dependsOn"] = new List<object?> { $"${{{previous}}}" } };
            program.AddInfraResource(key, "azure-native:managedidentity:FederatedIdentityCredential", definition);
            previous = key;
        }

        // Last, so that the callbacks see the credentials too.
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
    }

    private string DefaultAudience(PulumiStackResource stack, string credential) =>
        AzureCloud.TryGetCurrent(stack, out var cloud)
            ? cloud.TokenExchangeAudience
            : throw new InvalidOperationException(
                $"Federated credential '{credential}' of '{Name}': no default audience for Azure cloud '{AzureCloud.ConfiguredName(stack)}'. Pass the audience explicitly.");

    internal static string Escape(string literal) => ComputeContainer.EscapeLiteral(literal);

    public PulumiOutputReference ClientId => new(this, $"{Id}ClientId");
    public PulumiOutputReference PrincipalId => new(this, $"{Id}PrincipalId");
    public PulumiOutputReference IdentityId => new(this, $"{Id}Id");
}

internal sealed record FederatedCredential(string Name, object Issuer, object Subject, string? Audience);
