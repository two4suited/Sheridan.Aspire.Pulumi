using System.Diagnostics.CodeAnalysis;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>The values that differ between the public Azure cloud and the sovereign ones.</summary>
internal sealed record AzureCloud(string TokenExchangeAudience, string AppServiceDomain)
{
    public static readonly AzureCloud Public = new("api://AzureADTokenExchange", "azurewebsites.net");

    // Pulumi YAML has no equivalent of Bicep's environment().name, so the cloud comes from the same
    // well-known settings azure-native reads before it falls back to the Azure CLI or a metadata host.
    public static string? ConfiguredName(PulumiStackResource stack) =>
        new[]
        {
            stack.StackConfig.GetValueOrDefault("azure-native:environment"),
            Environment.GetEnvironmentVariable("ARM_ENVIRONMENT"),
            Environment.GetEnvironmentVariable("AZURE_ENVIRONMENT"),
        }.FirstOrDefault(v => !string.IsNullOrEmpty(v));

    /// <summary>The cloud the stack deploys to; false for a name that isn't known here.</summary>
    public static bool TryGetCurrent(PulumiStackResource stack, [NotNullWhen(true)] out AzureCloud? cloud)
    {
        // azure-native FromName accepts these aliases, case-insensitively.
        cloud = ConfiguredName(stack)?.ToLowerInvariant() switch
        {
            null or "public" or "azurecloud" => Public,
            "usgov" or "usgovernment" or "azureusgovernment" or "azureusgovernmentcloud" or "usgovernmentl4"
                => new("api://AzureADTokenExchangeUSGov", "azurewebsites.us"),
            "china" or "azurechinacloud" => new("api://AzureADTokenExchangeChina", "chinacloudsites.cn"),
            _ => null,
        };
        return cloud is not null;
    }

    /// <summary>The cloud the stack deploys to; throws for a name that isn't known here.</summary>
    public static AzureCloud Current(PulumiStackResource stack) =>
        TryGetCurrent(stack, out var cloud) ? cloud : throw new InvalidOperationException($"Azure cloud '{ConfiguredName(stack)}' of stack '{stack.Name}' is not known.");
}
