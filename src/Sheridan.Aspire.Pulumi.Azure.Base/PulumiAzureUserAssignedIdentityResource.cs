using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>A user-assigned managed identity provisioned by Pulumi (mirrors Aspire's AzureUserAssignedIdentityResource).</summary>
public sealed class PulumiAzureUserAssignedIdentityResource(string name) : PulumiAzureResource(name)
{
    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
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
                    program.OnCompleted(() => properties[property] = resolver.ResolveAsync(value).GetAwaiter().GetResult());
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
    }

    // Pulumi YAML has no equivalent of Bicep's environment().name, so the cloud comes from the same
    // well-known settings azure-native reads before it falls back to the Azure CLI or a metadata host.
    private string DefaultAudience(PulumiStackResource stack, string credential)
    {
        var cloud = FirstNonEmpty(
            stack.StackConfig.GetValueOrDefault("azure-native:environment"),
            Environment.GetEnvironmentVariable("ARM_ENVIRONMENT"),
            Environment.GetEnvironmentVariable("AZURE_ENVIRONMENT"));
        // azure-native FromName accepts these aliases, case-insensitively.
        return cloud?.ToLowerInvariant() switch
        {
            null or "public" or "azurecloud" => "api://AzureADTokenExchange",
            "usgov" or "usgovernment" or "azureusgovernment" or "azureusgovernmentcloud" or "usgovernmentl4"
                => "api://AzureADTokenExchangeUSGov",
            "china" or "azurechinacloud" => "api://AzureADTokenExchangeChina",
            _ => throw new InvalidOperationException(
                $"Federated credential '{credential}' of '{Name}': no default audience for Azure cloud '{cloud}'. Pass the audience explicitly."),
        };
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
            if (!string.IsNullOrEmpty(value)) return value;
        return null;
    }

    internal static string Escape(string literal) => literal.Replace("${", "$${");

    public PulumiOutputReference ClientId => new(Stack ?? throw Unbound(), $"{Id}ClientId");
    public PulumiOutputReference PrincipalId => new(Stack ?? throw Unbound(), $"{Id}PrincipalId");
    public PulumiOutputReference IdentityId => new(Stack ?? throw Unbound(), $"{Id}Id");

    private InvalidOperationException Unbound() => new($"'{Name}' has not been bound to a Pulumi stack; call WithPulumiStack().");
}

internal sealed record FederatedCredential(string Name, object Issuer, object Subject, string? Audience);
