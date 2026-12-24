using Sheridan.Aspire.Pulumi.Azure.Functions;
using System.Text.RegularExpressions;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.FrontDoor;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class CrossStackTests
{
    private static readonly string FunctionsPath = TestProjects.Create("CrossStack.Functions.csproj");

    [Fact]
    public async Task A_role_for_another_stacks_identity_is_assigned_in_the_identitys_stack()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            var data = builder.AddPulumiStack("data", "dev");
            var apps = builder.AddPulumiStack("apps", "dev");
            var storage = builder.AddPulumiAzureStorage("storage", builder.Rg("storage")).WithPulumiStack(data);
            var cosmos = builder.AddPulumiAzureCosmosDB("cosmos", builder.Rg("cosmos")).WithPulumiStack(data);
            var env = builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env")).WithPulumiStack(apps);
            builder.AddContainer("web", "nginx").WithComputeEnvironment(env)
                .WithReference(storage.AddBlobs("blobs")).WithReference(cosmos);
        });

        var (data, apps) = Programs(yaml, "data", "apps");
        Assert.DoesNotContain("RoleAssignment", data);
        Assert.Contains("xs_storage_id: \"${storage.id}\"", data);
        Assert.Contains("storageenvBlobRoleAssignment", apps);
        Assert.Contains("name: \"${pulumi.organization}/data/dev\"", apps);
        Assert.Contains("${stackRefdata.outputs[\\\"xs_storage_id\\\"]}", apps);
        Assert.Contains("SqlResourceSqlRoleAssignment", apps);
    }

    [Fact]
    public async Task An_environment_reads_the_delegated_subnet_of_another_stack()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            var network = builder.AddPulumiStack("network", "dev").WithOrganization("contoso");
            var apps = builder.AddPulumiStack("apps", "dev").WithOrganization("contoso");
            var vnet = builder.AddPulumiVirtualNetwork("vnet", builder.Rg("vnet")).WithPulumiStack(network);
            var subnet = vnet.AddSubnet("aca", "10.0.0.0/23");
            builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env")).WithPulumiStack(apps).WithDelegatedSubnet(subnet);
        });

        var (network, apps) = Programs(yaml, "network", "apps");
        Assert.Contains("xs_vnetaca_id: \"${vnetaca.id}\"", network);
        Assert.Contains("name: \"contoso/network/dev\"", apps);
        Assert.Contains("${stackRefnetwork.outputs[\\\"xs_vnetaca_id\\\"]}", apps);
    }

    [Fact]
    public async Task Anything_else_that_reads_another_stack_is_not_published()
    {
        var (_, failure) = await PublishRunner.PublishAsync(builder =>
        {
            var apps = builder.AddPulumiStack("apps", "dev");
            var edge = builder.AddPulumiStack("edge", "dev");
            var env = builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env")).WithPulumiStack(apps);
            var web = builder.AddContainer("web", "nginx").WithHttpEndpoint(targetPort: 8080).WithExternalHttpEndpoints()
                .WithComputeEnvironment(env);
            builder.AddPulumiFrontDoor("fd", builder.Rg("fd")).WithPulumiStack(edge).WithOrigin(web);
        });

        Assert.Contains("reads resources of other Pulumi stacks", failure?.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_role_on_a_subnet_of_another_stack_stays_with_its_identity(bool loadBalancer)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            var data = builder.AddPulumiStack("data", "dev");
            var apps = builder.AddPulumiStack("apps", "dev");
            var vnet = builder.AddPulumiVirtualNetwork("vnet", builder.Rg("vnet")).WithPulumiStack(data);
            var subnet = vnet.AddSubnet("nodes", "10.0.0.0/22");
            var aks = builder.AddPulumiAzureKubernetesEnvironment("aks", builder.Rg("aks")).WithPulumiStack(apps);
            if (loadBalancer) aks.AddLoadBalancer("alb", subnet);
            else aks.WithSubnet(subnet);
        });

        var (data, apps) = Programs(yaml, "data", "apps");
        Assert.DoesNotContain("stackRef", data);
        Assert.Contains("SubnetJoin", apps);
        Assert.Contains("${stackRefdata.outputs[\\\"xs_vnetnodes_id\\\"]}", apps);
    }

    [Fact]
    public async Task A_role_without_a_reference_and_a_functions_host_storage_work_across_stacks()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            var data = builder.AddPulumiStack("data", "dev");
            var apps = builder.AddPulumiStack("apps", "dev");
            var storage = builder.AddPulumiAzureStorage("storage", builder.Rg("storage")).WithPulumiStack(data);
            var kv = builder.AddPulumiAzureKeyVault("kv", builder.Rg("kv")).WithPulumiStack(data);
            var env = builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env")).WithPulumiStack(apps);
            builder.AddContainer("web", "nginx").WithComputeEnvironment(env)
                .WithRoleAssignments(kv, AzureKeyVaultRole.KeyVaultSecretsUser);
        });

        var (data, apps) = Programs(yaml, "data", "apps");
        Assert.DoesNotContain("RoleAssignment", data);
        Assert.Contains("xs_kv_id", data);
        Assert.Contains("RoleAssignment", apps);
    }

    [Fact]
    public async Task A_functions_project_reads_its_host_storage_from_another_stack()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            var data = builder.AddPulumiStack("data", "dev");
            var apps = builder.AddPulumiStack("apps", "dev");
            var storage = builder.AddPulumiAzureStorage("storage", builder.Rg("storage").WithPulumiStack(data)).WithPulumiStack(data);
            var kv = builder.AddPulumiAzureKeyVault("kv", builder.Rg("kv").WithPulumiStack(apps)).WithPulumiStack(apps);
            var env = builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env").WithPulumiStack(apps)).WithPulumiStack(apps);
            builder.AddPulumiAzureFunctionsProject("funcs", builder.Rg("funcs").WithPulumiStack(apps), FunctionsPath).WithComputeEnvironment(env)
                .WithHostStorage(storage).WithReference(kv);
        });

        var (data, apps) = Programs(yaml, "data", "apps");
        Assert.DoesNotContain("RoleAssignment", data);
        Assert.Contains("StorageAccountContributorRoleAssignment", apps);
    }

    // The publish helper concatenates one program per stack, each starting with its project name.
    private static (string First, string Second) Programs(string yaml, string first, string second)
    {
        var programs = yaml.Split("runtime: yaml");
        var names = yaml.Split('\n').Where(l => l.StartsWith("name: ", StringComparison.Ordinal)).Select(l => l[6..].Trim().Trim('"')).ToList();
        string Of(string name) => programs[names.IndexOf(name) + 1];
        return (Of(first), Of(second));
    }
}
