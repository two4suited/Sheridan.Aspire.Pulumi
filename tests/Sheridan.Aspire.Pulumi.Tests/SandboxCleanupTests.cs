using Sheridan.Aspire.Pulumi.Azure.Sandboxes;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public sealed class SandboxCleanupTests
{
    private static readonly Dictionary<string, string> Owned = new() { ["aspire-owner"] = "me", ["aspire-resource"] = "web" };

    private static Dictionary<string, string> Labels(string owner, string resource, string deploy) =>
        new() { ["aspire-owner"] = owner, ["aspire-resource"] = resource, ["aspire-deploy"] = deploy };

    [Fact]
    public void Only_items_with_the_labels_of_the_deployment_are_deleted()
    {
        Assert.True(AzureSandboxDeployment.IsDeletable(Labels("me", "web", "old"), Owned, "new"));
        Assert.True(AzureSandboxDeployment.IsDeletable(Labels("me", "web", "new"), Owned, keepDeployId: null));

        Assert.False(AzureSandboxDeployment.IsDeletable(Labels("me", "web", "new"), Owned, "new"));
        Assert.False(AzureSandboxDeployment.IsDeletable(Labels("other", "web", "old"), Owned, "new"));
        Assert.False(AzureSandboxDeployment.IsDeletable(Labels("me", "api", "old"), Owned, "new"));
        Assert.False(AzureSandboxDeployment.IsDeletable([], Owned, keepDeployId: null));
        Assert.False(AzureSandboxDeployment.IsDeletable(null, Owned, keepDeployId: null));
    }
}
