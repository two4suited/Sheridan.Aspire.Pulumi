using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Base;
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
            var first = builder.AddPulumiVirtualNetwork("first", builder.Rg("first")).AddSubnet("pe1", "10.0.1.0/24");
            var second = builder.AddPulumiVirtualNetwork("second", builder.Rg("second"), "10.1.0.0/16").AddSubnet("pe2", "10.1.1.0/24");
            var a = builder.AddPulumiPrivateLinkTarget("blobsa", "/subscriptions/s/a", "blob", "privatelink.blob.core.windows.net");
            var b = builder.AddPulumiPrivateLinkTarget("blobsb", "/subscriptions/s/b", "blob", "privatelink.blob.core.windows.net");
            first.AddPrivateEndpoint(a);
            second.AddPrivateEndpoint(b);
            var third = builder.AddPulumiVirtualNetwork("third", builder.Rg("third"), "10.2.0.0/16");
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
        Assert.Contains(" privatelinkBlobCoreWindowsNetfirstVnetLink: type: azure-native:privatedns:VirtualNetworkLink ", flat);
        Assert.Contains(" privatelinkBlobCoreWindowsNetsecondVnetLink: ", flat);
        Assert.Contains("virtualNetwork: id: ${second.id}", flat);
    }

    [Theory]
    [InlineData("first", "second")]
    [InlineData("second", "first")]
    public async Task Link_ids_do_not_depend_on_the_order_of_the_networks(string one, string other)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            var networks = new[] { one, other }.ToDictionary(n => n, n => builder.AddPulumiVirtualNetwork(n, builder.Rg(n)));
            foreach (var network in networks.Values)
                builder.GetOrCreatePrivateDnsZone("privatelink.blob.core.windows.net", network.Resource);
        });
        var flat = string.Join(' ', yaml.Replace("\"", "").Replace("'", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains(" privatelinkBlobCoreWindowsNetfirstVnetLink: ", flat);
        Assert.Contains(" privatelinkBlobCoreWindowsNetsecondVnetLink: ", flat);
        // Only the first network's link takes over the name a zone's first link had up to 3.9.2.
        Assert.Equal(1, Count(flat, "aliases:"));
        var aliased = flat[flat.IndexOf($" privatelinkBlobCoreWindowsNet{one}VnetLink: ", StringComparison.Ordinal)..];
        Assert.Contains("urn:pulumi:${pulumi.stack}::${pulumi.project}::azure-native:privatedns:VirtualNetworkLink::privatelinkBlobCoreWindowsNetVnetLink",
            aliased[..(aliased.IndexOf("aliases:", StringComparison.Ordinal) + 200)]);
        Assert.Equal(one, System.Text.RegularExpressions.Regex.Match(aliased, @"virtualNetwork: id: \$\{(\w+)\.id\}").Groups[1].Value);
    }

    [Fact]
    public void Each_stack_gets_its_own_zone()
    {
        const string Zone = "privatelink.blob.core.windows.net";
        var builder = DistributedApplication.CreateBuilder();
        var a = builder.AddPulumiStack("a", "dev");
        var b = builder.AddPulumiStack("b", "dev");
        IResourceBuilder<PulumiPrivateDnsZoneResource> Link(string network, IResourceBuilder<PulumiStackResource> stack) =>
            builder.GetOrCreatePrivateDnsZone(Zone, builder.AddPulumiVirtualNetwork(network, builder.Rg(network)).WithPulumiStack(stack).Resource);

        var first = Link("one", a).Resource;
        var second = Link("two", b).Resource;
        var third = Link("three", b).Resource;

        Assert.NotSame(first, second);
        Assert.Same(second, third);
        Assert.Equal("privatelink-blob-core-windows-net-two", second.Name);
        Assert.Equal(["two", "three"], second.VirtualNetworks.Select(n => n.Name));
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;
}
