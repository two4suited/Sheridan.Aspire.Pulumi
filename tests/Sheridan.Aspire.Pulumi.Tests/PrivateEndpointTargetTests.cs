using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.ServiceBus;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class PrivateEndpointTargetTests
{
    private static Task<string> YamlAsync(Action<IDistributedApplicationBuilder, IResourceBuilder<PulumiSubnetResource>> model) =>
        PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("app", "dev");
            model(builder, builder.AddPulumiVirtualNetwork("vnet").AddSubnet("endpoints", "10.0.1.0/24"));
        });

    [Theory]
    [InlineData("blob")]
    [InlineData("queue")]
    [InlineData("table")]
    [InlineData("dfs")]
    public async Task A_storage_service_gets_an_endpoint_and_the_account_leaves_the_public_network(string group)
    {
        var yaml = await YamlAsync((b, subnet) =>
        {
            var storage = b.AddPulumiStorage("storage");
            switch (group)
            {
                case "blob": subnet.AddPrivateEndpoint(storage.AddBlobs("blobs")); break;
                case "queue": subnet.AddPrivateEndpoint(storage.AddQueues("queues")); break;
                case "table": subnet.AddPrivateEndpoint(storage.AddTables("tables")); break;
                default: subnet.AddPrivateEndpoint(storage.AddDataLake("lake")); break;
            }
        });

        Assert.Contains($"privatelink.{group}.core.windows.net", yaml);
        Assert.Contains($"- \"{group}\"", yaml);
        Assert.Contains("privateLinkServiceId: \"${storage.id}\"", yaml);
        Assert.Contains("publicNetworkAccess: \"Disabled\"", yaml);
    }

    [Fact]
    public async Task Key_vault_and_cosmos_get_endpoints()
    {
        var yaml = await YamlAsync((b, subnet) =>
        {
            subnet.AddPrivateEndpoint(b.AddPulumiAzureKeyVault("vault"));
            subnet.AddPrivateEndpoint(b.AddPulumiCosmosDB("cosmos"));
        });

        Assert.Contains("privatelink.vaultcore.azure.net", yaml);
        Assert.Contains("privatelink.documents.azure.com", yaml);
        Assert.Equal(2, yaml.Split("publicNetworkAccess: \"Disabled\"").Length - 1);
    }

    [Fact]
    public async Task A_service_bus_with_an_endpoint_is_premium_and_comes_after_its_queues()
    {
        var yaml = await YamlAsync((b, subnet) =>
        {
            var bus = b.AddPulumiAzureServiceBus("bus");
            bus.AddServiceBusQueue("orders");
            subnet.AddPrivateEndpoint(bus);
        });

        Assert.Contains("name: \"Premium\"", yaml);
        Assert.Contains("privatelink.servicebus.windows.net", yaml);
        Assert.Contains("publicNetworkAccess: \"Disabled\"", yaml);
        Assert.Contains("- \"${busOrders}\"", yaml);
    }

    [Fact]
    public async Task A_service_bus_set_to_another_sku_is_refused()
    {
        var (_, error) = await PublishRunner.PublishAsync(b =>
        {
            b.AddPulumiStack("app", "dev");
            var bus = b.AddPulumiAzureServiceBus("bus");
            bus.Resource.Sku = "Standard";
            b.AddPulumiVirtualNetwork("vnet").AddSubnet("endpoints", "10.0.1.0/24").AddPrivateEndpoint(bus);
        });

        Assert.Contains("Premium", error?.ToString());
    }

    [Fact]
    public async Task Endpoints_of_one_account_are_created_one_after_the_other()
    {
        var yaml = await YamlAsync((b, subnet) =>
        {
            var storage = b.AddPulumiStorage("storage");
            subnet.AddPrivateEndpoint(storage.AddBlobs("blobs"));
            subnet.AddPrivateEndpoint(storage.AddQueues("queues"));
        });

        Assert.Contains("- \"${endpointsBlobsPe}\"", yaml);
    }

    [Fact]
    public void An_endpoint_is_not_ordered_after_what_reads_it_or_waits_for_an_app()
    {
        var program = new PulumiProgram();
        Dictionary<string, object?> Resource(object? properties = null, params object?[] dependsOn) => new()
        {
            ["type"] = "test:index:Thing",
            ["properties"] = properties ?? new Dictionary<string, object?>(),
            ["options"] = new Dictionary<string, object?> { ["dependsOn"] = dependsOn.ToList() },
        };
        program.Resources["endpoint"] = Resource();
        program.Resources["plain"] = Resource();
        program.Resources["reader"] = Resource(dependsOn: "${endpoint}");
        program.AddAppResource("app", Resource());
        program.Resources["waits"] = Resource(dependsOn: "${app}");

        program.OrderAfter("endpoint", ["plain", "reader", "waits", "missing"]);
        program.ApplyOrderings();

        var options = (IDictionary<string, object?>)((IDictionary<string, object?>)program.Resources["endpoint"]!)["options"]!;
        Assert.Equal(["${plain}"], (IEnumerable<object?>)options["dependsOn"]!);
    }

    [Fact]
    public async Task A_read_through_an_output_reference_is_seen_when_an_endpoint_is_ordered()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            var stack = b.AddPulumiStack("app", "dev");
            var vault = b.AddPulumiAzureKeyVault("vault");
            vault.ConfigureInfrastructure(infra => infra.Program.Resources["late"] = new Dictionary<string, object?>
            {
                ["type"] = "random:index/randomId:RandomId",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["vaultName"] = "${vault.name}",
                    ["prefix"] = new PulumiOutputReference(stack.Resource, "endpointsVaultPeName"),
                },
            });
            b.AddPulumiVirtualNetwork("vnet").AddSubnet("endpoints", "10.0.1.0/24").AddPrivateEndpoint(vault);
        });

        Assert.DoesNotContain("- \"${late}\"", yaml);
    }

    [Fact]
    public async Task A_resource_without_properties_does_not_stop_an_endpoint()
    {
        var yaml = await YamlAsync((b, subnet) =>
        {
            var vault = b.AddPulumiAzureKeyVault("vault");
            vault.ConfigureInfrastructure(infra => infra.Program.Resources["bare"] = new Dictionary<string, object?> { ["type"] = "random:index/randomId:RandomId" });
            subnet.AddPrivateEndpoint(vault);
        });

        Assert.Contains("privatelink.vaultcore.azure.net", yaml);
    }

    [Fact]
    public void A_part_of_a_storage_account_cannot_join_a_perimeter()
    {
        var builder = DistributedApplication.CreateBuilder();
        var blobs = builder.AddPulumiStorage("storage").AddBlobs("blobs");

        var error = Assert.Throws<ArgumentException>(
            () => blobs.WithNetworkSecurityPerimeter(builder.AddPulumiNetworkSecurityPerimeter("nsp")));

        Assert.Contains("associate that resource", error.Message);
    }
}
