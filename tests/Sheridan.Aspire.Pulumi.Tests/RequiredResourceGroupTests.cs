using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.OperationalInsights;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class RequiredResourceGroupTests
{
    [Fact]
    public async Task Resources_share_the_group_they_are_given()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("app", "dev");
            var rg = b.AddPulumiAzureResourceGroup("shared");
            b.AddPulumiAzureKeyVault("vault", rg);
            b.AddPulumiLogAnalyticsWorkspace("logs", rg);
        });

        Assert.Equal(1, yaml.Split("azure-native:resources:ResourceGroup").Length / 2);
        Assert.DoesNotContain("vaultRg", yaml);
        Assert.DoesNotContain("logsRg", yaml);
    }

    [Fact]
    public async Task An_existing_group_is_named_and_not_provisioned()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            // Both stacks can use an existing group: it is only a name.
            var data = b.AddPulumiStack("data", "dev");
            var apps = b.AddPulumiStack("apps", "dev");
            var rg = b.AddPulumiAzureResourceGroup("shared").AsExisting("platform-rg").WithPulumiStack(data);
            b.AddPulumiAzureKeyVault("vault", rg).WithPulumiStack(data);
            b.AddPulumiLogAnalyticsWorkspace("logs", rg).WithPulumiStack(apps);
        });

        Assert.Equal(2, yaml.Split("resourceGroupName: \"platform-rg\"").Length - 1);
        Assert.DoesNotContain("azure-native:resources:ResourceGroup", yaml);
    }

    [Fact]
    public async Task A_resource_without_a_group_fails_to_publish()
    {
        var (_, error) = await PublishRunner.PublishAsync(b =>
        {
            b.AddPulumiStack("app", "dev");
            b.AddResource(new PulumiAzureKeyVaultResource("vault"));
        });

        Assert.Contains("'vault' has no resource group", error?.ToString());
    }

    [Fact]
    public void An_existing_group_name_is_validated()
    {
        var group = DistributedApplication.CreateBuilder().AddPulumiAzureResourceGroup("shared");

        Assert.Throws<ArgumentException>(() => group.AsExisting("ends.with.period."));
    }
}
