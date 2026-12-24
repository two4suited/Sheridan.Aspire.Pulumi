using System.Text.RegularExpressions;
using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.PostgreSQL;
using Sheridan.Aspire.Pulumi.Azure.Redis;
using Sheridan.Aspire.Pulumi.Azure.Sandboxes;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>The deploying principal is a user locally and a service principal in CI, so its role assignments must not name a type.</summary>
public sealed class DeployerRoleAssignmentTests
{
    [Theory]
    [InlineData("sandboxes")]
    [InlineData("keyvault")]
    [InlineData("cosmos")]
    [InlineData("redis")]
    [InlineData("postgres")]
    public async Task Deployer_role_assignments_have_no_principal_type(string kind)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            switch (kind)
            {
                case "sandboxes": builder.AddPulumiSandboxGroup("res", builder.Rg("res")); break;
                case "keyvault": builder.AddPulumiAzureKeyVault("res", builder.Rg("res")).WithDeployerRoleAssignments(AzureKeyVaultRole.KeyVaultSecretsOfficer); break;
                case "cosmos": builder.AddPulumiAzureCosmosDB("res", builder.Rg("res")).WithAccessKeyAuthentication(); break;
                case "redis": builder.AddPulumiAzureRedis("res", builder.Rg("res")).WithAccessKeyAuthentication(); break;
                case "postgres": builder.AddPulumiAzurePostgresFlexibleServer("res", builder.Rg("res")).WithPasswordAuthentication(); break;
            }
        });

        // Each resource is a two-space indented block.
        var deployer = Regex.Split(yaml, @"\n(?=  \w)").Where(b => b.Contains("authorization:RoleAssignment") && b.Contains("${clientConfig.objectId}")).ToList();
        Assert.NotEmpty(deployer);
        Assert.All(deployer, b => Assert.DoesNotContain("principalType", b));
    }
}
