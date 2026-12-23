using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Provisioning;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class ExistingResourceGroupTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_group_given_to_AsExisting_wins_over_WithResourceGroup(bool groupFirst)
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("app", "dev");
            var group = b.AddPulumiAzureResourceGroup("rg");
            var vault = b.AddPulumiAzureKeyVault("vault");
            if (groupFirst) vault.WithResourceGroup(group);
            vault.AsExisting("shared", "shared-rg");
            if (!groupFirst) vault.WithResourceGroup(group);
        });

        Assert.Contains("resourceGroupName: \"shared-rg\"", yaml);
        Assert.DoesNotContain("resourceGroupName: \"${rg.name}\"", yaml);
    }

    [Theory]
    [InlineData("a$$b", "a$$$b")]
    [InlineData("${x}", "$${x}")]
    [InlineData("$5 and $(y)", "$5 and $(y)")]
    public void A_literal_keeps_its_dollars(string literal, string escaped) => Assert.Equal(escaped, PulumiExpr.Literal(literal));
}
