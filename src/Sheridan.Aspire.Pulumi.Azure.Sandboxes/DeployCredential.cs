using Azure.Core;
using Azure.Identity;

namespace Sheridan.Aspire.Pulumi.Azure.Sandboxes;

/// <summary>
/// The credential of the data-plane deploy steps. It tries the environment and then <c>az login</c>, which the stack itself is
/// deployed with, before <see cref="DefaultAzureCredential"/>: that one tries a managed identity first, and on a machine without
/// one the probe can fail in a way that ends the chain before it reaches the Azure CLI.
/// </summary>
internal static class DeployCredential
{
    internal static TokenCredential Create() =>
        new ChainedTokenCredential(new EnvironmentCredential(), new AzureCliCredential(), new DefaultAzureCredential());
}
