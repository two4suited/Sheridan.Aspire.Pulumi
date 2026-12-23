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
    public async Task Service_bus_needs_the_premium_sku()
    {
        var (_, error) = await PublishRunner.PublishAsync(b =>
        {
            b.AddPulumiStack("app", "dev");
            b.AddPulumiVirtualNetwork("vnet").AddSubnet("endpoints", "10.0.1.0/24")
                .AddPrivateEndpoint(b.AddPulumiAzureServiceBus("bus"));
        });

        Assert.Contains("Premium", error?.ToString());

        var yaml = await YamlAsync((b, subnet) =>
        {
            var bus = b.AddPulumiAzureServiceBus("bus");
            bus.Resource.Sku = "Premium";
            subnet.AddPrivateEndpoint(bus);
        });
        Assert.Contains("privatelink.servicebus.windows.net", yaml);
        Assert.Contains("publicNetworkAccess: \"Disabled\"", yaml);
    }
}
