using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>One private DNS zone per zone name, linked to every virtual network that uses it.</summary>
public sealed class PrivateDnsZoneTests
{
    [Fact]
    public async Task Endpoints_for_a_service_in_two_networks_share_one_zone()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            var first = builder.AddPulumiVirtualNetwork("first").AddSubnet("pe1", "10.0.1.0/24");
            var second = builder.AddPulumiVirtualNetwork("second", "10.1.0.0/16").AddSubnet("pe2", "10.1.1.0/24");
            var a = builder.AddPulumiPrivateLinkTarget("blobsa", "/subscriptions/s/a", "blob", "privatelink.blob.core.windows.net");
            var b = builder.AddPulumiPrivateLinkTarget("blobsb", "/subscriptions/s/b", "blob", "privatelink.blob.core.windows.net");
            first.AddPrivateEndpoint(a);
            second.AddPrivateEndpoint(b);
            var third = builder.AddPulumiVirtualNetwork("third", "10.2.0.0/16");
            builder.GetOrCreatePrivateDnsZone("privatelink.blob.core.windows.net", third.Resource)
                .ConfigureInfrastructure(infra =>
                {
                    foreach (var link in infra.VirtualNetworkLinks) link.Set("registrationEnabled", true);
                });
        });
        var flat = string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(1, Count(flat, "type: azure-native:privatedns:PrivateZone "));
        Assert.Equal(3, Count(flat, "type: azure-native:privatedns:VirtualNetworkLink "));
        Assert.Equal(3, Count(flat, "registrationEnabled: true"));
        // The first link keeps its id, so that an upgrade doesn't replace it.
        Assert.Contains(" privatelinkBlobCoreWindowsNetVnetLink: type: azure-native:privatedns:VirtualNetworkLink ", flat);
        Assert.Contains(" privatelinkBlobCoreWindowsNetsecondVnetLink: ", flat);
        Assert.Contains("virtualNetwork: id: ${second.id}", flat);
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;
}
