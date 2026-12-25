using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class SqlPrivateEndpointTests
{
    private sealed record Model(
        IDistributedApplicationBuilder Builder, IResourceBuilder<PulumiVirtualNetworkResource> Network,
        IResourceBuilder<PulumiSubnetResource> Endpoints, IResourceBuilder<AzureSqlServerResource> Sql,
        IResourceBuilder<ContainerResource> Api);

    private static Task<(string Yaml, Exception? Error)> PublishAsync(Action<Model> model, bool reference = true) =>
        PublishRunner.PublishAsync(b =>
        {
            b.AddPulumiStack("app", "dev");
            var env = b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env"));
            var network = b.AddPulumiVirtualNetwork("vnet", b.Rg("vnet"));
            var endpoints = network.AddSubnet("endpoints", "10.0.1.0/24");
            var sql = b.AddPulumiSql("sql", b.Rg("sql"));
            var db = sql.AddDatabase("db");
            var api = b.AddContainer("api", "nginx");
            if (reference) api.WithReference(db);
            model(new(b, network, endpoints, sql, api));
        });

    private static async Task<string> YamlAsync(Action<Model> model, bool reference = true)
    {
        var (yaml, error) = await PublishAsync(model, reference);
        Assert.Null(error);
        return string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task The_server_leaves_the_public_network_and_the_role_script_runs_in_the_virtual_network()
    {
        var yaml = await YamlAsync(m => m.Endpoints.AddPrivateEndpoint(m.Sql));

        Assert.Contains("publicNetworkAccess: Disabled", yaml);
        Assert.DoesNotContain("azure-native:sql:FirewallRule", yaml);
        Assert.Contains("privatelink.database.windows.net", yaml);
        Assert.Contains("privatelink.file.core.windows.net", yaml);
        Assert.Contains("allowSharedKeyAccess: true", yaml);
        Assert.Contains("serviceName: Microsoft.ContainerInstance/containerGroups", yaml);
        Assert.Contains("addressPrefix: 10.0.255.248/29", yaml);
        Assert.Contains("containerSettings: subnetIds: - id: ${vnetsqlAciSubnet.id}", yaml);
        Assert.Contains("storageAccountSettings: storageAccountName: ${sqlStore.name}", yaml);
        Assert.Contains("roleDefinitions/69566ab7-960f-475b-8e7c-b3118f30c6bd scope: ${sqlStore.id}", yaml);
        foreach (var waited in new[] { "sqlAdminStorageRoleAssignment", "endpointsSqlPeDnsGroup", "endpointsSqlStoreFilesPeDnsGroup" })
            Assert.Contains($"- ${{{waited}}}", yaml);
    }

    [Fact]
    public async Task Without_an_endpoint_the_script_connects_publicly()
    {
        var yaml = await YamlAsync(_ => { });

        Assert.Contains("publicNetworkAccess: Enabled", yaml);
        Assert.Contains("azure-native:sql:FirewallRule", yaml);
        Assert.DoesNotContain("containerSettings", yaml);
        Assert.DoesNotContain("azure-native:storage:StorageAccount", yaml);
    }

    [Fact]
    public async Task Nothing_is_added_for_the_script_when_no_app_references_the_server()
    {
        var yaml = await YamlAsync(m => m.Endpoints.AddPrivateEndpoint(m.Sql), reference: false);

        Assert.Contains("publicNetworkAccess: Disabled", yaml);
        Assert.DoesNotContain("AzurePowerShellScript", yaml);
        Assert.DoesNotContain("azure-native:storage:StorageAccount", yaml);
        Assert.DoesNotContain("Microsoft.ContainerInstance", yaml);
    }

    [Fact]
    public async Task The_script_subnet_and_storage_can_be_chosen()
    {
        var yaml = await YamlAsync(m =>
        {
            var subnet = m.Network.AddSubnet("scripts", "10.0.2.0/29");
            var storage = m.Builder.AddPulumiStorage("files", m.Builder.Rg("files"));
            m.Sql.WithAdminDeploymentScriptSubnet(subnet).WithAdminDeploymentScriptStorage(storage);
            m.Endpoints.AddPrivateEndpoint(m.Sql);
        });

        Assert.Contains("subnetIds: - id: ${vnetscripts.id}", yaml);
        Assert.Contains("storageAccountName: ${files.name}", yaml);
        Assert.Contains("allowSharedKeyAccess: true", yaml);
        Assert.DoesNotContain("sqlStore", yaml);
        Assert.DoesNotContain("aciSubnet", yaml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Two_servers_can_share_the_script_storage()
    {
        var yaml = await YamlAsync(m =>
        {
            var storage = m.Builder.AddPulumiStorage("files", m.Builder.Rg("files"));
            var other = m.Builder.AddPulumiSql("other", m.Builder.Rg("other")).WithAdminDeploymentScriptStorage(storage);
            m.Api.WithReference(other.AddDatabase("otherdb"));
            m.Sql.WithAdminDeploymentScriptStorage(storage);
            m.Endpoints.AddPrivateEndpoint(m.Sql);
            m.Endpoints.AddPrivateEndpoint(other);
        });

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(yaml, "groupIds: - file "));
        Assert.Equal(2, yaml.Split("storageAccountName: ${files.name}").Length - 1);
        Assert.Contains("addressPrefix: 10.0.255.240/29", yaml);
    }

    [Fact]
    public async Task The_scripts_run_one_after_the_other()
    {
        var yaml = await YamlAsync(m =>
        {
            m.Api.WithReference(m.Sql.AddDatabase("second"));
            m.Endpoints.AddPrivateEndpoint(m.Sql);
        });

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(yaml, @"- \$\{sqldbenvRoles\}"));
    }

    [Fact]
    public async Task Long_server_names_that_start_alike_get_their_own_storage()
    {
        var yaml = await YamlAsync(m =>
        {
            foreach (var name in new[] { "orders-sql-east", "orders-sql-west" })
            {
                var server = m.Builder.AddPulumiSql(name, m.Builder.Rg(name));
                m.Api.WithReference(server.AddDatabase(name + "-db"));
                m.Endpoints.AddPrivateEndpoint(server);
            }
        });

        Assert.Equal(2, yaml.Split("storageAccountName: ${order").Length - 1);
    }

    [Fact]
    public async Task The_script_subnet_can_be_in_the_second_endpoints_network()
    {
        var yaml = await YamlAsync(m =>
        {
            var other = m.Builder.AddPulumiVirtualNetwork("other", m.Builder.Rg("other"), "10.1.0.0/16");
            var endpoints = other.AddSubnet("otherendpoints", "10.1.1.0/24");
            m.Sql.WithAdminDeploymentScriptSubnet(other.AddSubnet("scripts", "10.1.2.0/24"));
            m.Endpoints.AddPrivateEndpoint(m.Sql);
            endpoints.AddPrivateEndpoint(m.Sql);
        });

        Assert.Contains("subnetIds: - id: ${otherscripts.id}", yaml);
    }

    [Fact]
    public async Task A_script_subnet_that_holds_endpoints_is_refused()
    {
        var (_, error) = await PublishAsync(m =>
        {
            m.Sql.WithAdminDeploymentScriptSubnet(m.Endpoints);
            m.Endpoints.AddPrivateEndpoint(m.Sql);
        });

        Assert.Contains("WithAdminDeploymentScriptSubnet", error?.ToString());
    }

    [Fact]
    public async Task An_existing_virtual_network_needs_a_chosen_script_subnet()
    {
        var (_, error) = await PublishAsync(m =>
        {
            m.Network.AsExisting("shared-vnet", "shared-rg");
            m.Endpoints.AddPrivateEndpoint(m.Sql);
        });

        Assert.Contains("WithAdminDeploymentScriptSubnet", error?.ToString());
        Assert.Contains("existing virtual network", error?.ToString());
    }

    [Fact]
    public async Task The_script_runs_in_the_chosen_subnet_of_an_existing_virtual_network()
    {
        var yaml = await YamlAsync(m =>
        {
            m.Network.AsExisting("shared-vnet", "shared-rg");
            m.Sql.WithAdminDeploymentScriptSubnet(m.Network.AddSubnet("scripts", "10.0.2.0/29"));
            m.Endpoints.AddPrivateEndpoint(m.Sql);
        });

        Assert.Contains("subnetIds: - id: ${vnetscripts.id}", yaml);
        Assert.DoesNotContain("aciSubnet", yaml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Firewall_rules_with_an_endpoint_are_refused()
    {
        var (_, error) = await PublishAsync(m =>
        {
            m.Sql.WithFirewallRule("office", "203.0.113.0", "203.0.113.255");
            m.Endpoints.AddPrivateEndpoint(m.Sql);
        });

        Assert.Contains("WithFirewallRule", error?.ToString());
    }

    [Theory]
    [InlineData("10.0.0.0/16", "10.0.1.0/24", "10.0.255.248/29")]
    [InlineData("10.0.0.0/24", "10.0.0.128/25", "10.0.0.120/29")]
    [InlineData("10.0.0.0/28", "10.0.0.8/29", "10.0.0.0/29")]
    [InlineData("10.0.0.0/28", "10.0.0.0/28", null)]
    [InlineData("10.0.0.0/30", "", null)]
    public void The_script_subnet_takes_the_highest_free_range(string space, string used, string? expected) =>
        Assert.Equal(expected, SqlPrivateScriptNetwork.FreePrefix(space, [used]));
}
