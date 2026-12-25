using System.Runtime.CompilerServices;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.ContainerRegistry;
using Sheridan.Aspire.Pulumi.Azure.Foundry;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Provisioning;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>
/// The private DNS zones, links and zone groups of AppHosts that people have deployed, against the files in PrivateDnsBaselines.
/// Those come from the version before #435 and #423 were fixed: a difference makes the next deploy of such an AppHost replace DNS
/// resources, which can fail or stop names from resolving, so don't regenerate them to get a test to pass. For a new shape, run
/// this class with UPDATE_PRIVATE_DNS_BASELINES=1 on the released version.
/// </summary>
public sealed class PrivateDnsDeployedShapesTests
{
    private const string Blob = "privatelink.blob.core.windows.net";
    private const string ContainerApps = "privatelink.eastus.azurecontainerapps.io";

    private static readonly Dictionary<string, Action<IDistributedApplicationBuilder>> Shapes = new()
    {
        ["one-network"] = b =>
        {
            Stack(b);
            var subnet = Subnet(b, "first", 0);
            subnet.AddPrivateEndpoint(Target(b, "shared"));
            subnet.AddPrivateEndpoint(b.AddPulumiFoundry("foundry", b.Rg("ai")));
        },
        ["one-resource-in-two-networks"] = b =>
        {
            Stack(b);
            OneResourceInTwoNetworks(b, Subnet(b, "first", 0), Subnet(b, "second", 1));
        },
        ["one-resource-in-two-networks-of-one-group"] = b =>
        {
            Stack(b);
            var (first, second) = SubnetsInOneGroup(b);
            OneResourceInTwoNetworks(b, first, second);
        },
        ["zone-linked-before-the-endpoints"] = b =>
        {
            Stack(b);
            var (first, second) = (Subnet(b, "first", 0), Subnet(b, "second", 1));
            b.GetOrCreatePrivateDnsZone(Blob, second.Resource.Parent);
            OneResourceInTwoNetworks(b, first, second);
        },
        ["zone-configured-through-the-second-network"] = b =>
        {
            Stack(b);
            var (first, second) = SubnetsInOneGroup(b);
            OneResourceInTwoNetworks(b, first, second);
            b.GetOrCreatePrivateDnsZone(Blob, second.Resource.Parent)
                .WithResourceGroup(b.AddPulumiAzureResourceGroup("dns"))
                .ConfigureInfrastructure(infra =>
                {
                    infra.PrivateDnsZone.Set("tags.team", "platform");
                    foreach (var link in infra.VirtualNetworkLinks) link.Set("registrationEnabled", true);
                });
        },
        ["sql-in-two-networks-of-one-group"] = b =>
        {
            Stack(b);
            b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env"));
            var (first, second) = SubnetsInOneGroup(b);
            var sql = b.AddPulumiSql("sql", b.Rg("sql"));
            b.AddContainer("api", "nginx").WithReference(sql.AddDatabase("db"));
            sql.WithAdminDeploymentScriptSubnet(b.CreateResourceBuilder(second.Resource.Parent).AddSubnet("scripts", "10.1.2.0/29"));
            first.AddPrivateEndpoint(sql);
            second.AddPrivateEndpoint(sql);
        },
        ["two-stacks"] = b =>
        {
            foreach (var (name, index) in new[] { ("one", 0), ("two", 1) })
            {
                var stack = b.AddPulumiStack(name, "dev");
                b.AddPulumiVirtualNetwork($"{name}net", b.AddPulumiAzureResourceGroup($"{name}rg").WithPulumiStack(stack), $"10.{index}.0.0/16")
                    .WithPulumiStack(stack).AddSubnet($"pe{index}", $"10.{index}.1.0/24").AddPrivateEndpoint(Target(b, $"{name}target"));
            }
        },
        ["container-apps-default-region"] = b =>
        {
            Stack(b);
            Subnet(b, "first", 0).AddPrivateEndpoint(Environment(b, "aca"));
        },
        ["container-apps-region-in-app-host"] = b =>
        {
            Stack(b).WithConfig("location", "westus3");
            Subnet(b, "first", 0).AddPrivateEndpoint(Environment(b, "aca").WithLocation("westeurope"));
        },
        ["container-apps-two-zones"] = b =>
        {
            // Both environments are in westus3, but the second zone can't get the name the first one has.
            Stack(b).WithConfig("location", "westus3");
            var subnet = Subnet(b, "first", 0);
            subnet.AddPrivateEndpoint(Environment(b, "two"));
            subnet.AddPrivateEndpoint(Environment(b, "one").WithLocation("westus3"));
        },
        ["container-apps-mixed-regions-in-one-zone"] = b =>
        {
            Stack(b);
            var subnet = Subnet(b, "first", 0);
            subnet.AddPrivateEndpoint(Environment(b, "one"));
            var two = Environment(b, "two");
            subnet.AddPrivateEndpoint(two);
            two.WithLocation("westus3");
        },
        ["container-apps-existing"] = b =>
        {
            Stack(b).WithConfig("location", "westus3");
            var env = Environment(b, "aca").AsExisting("shared-env", "shared-rg")
                .WithAzureContainerRegistry(b.AddPulumiAzureContainerRegistry("acr", b.Rg("acr")));
            Subnet(b, "first", 0).AddPrivateEndpoint(env);
        },
        ["container-apps-region-from-configure-infrastructure"] = b =>
        {
            Stack(b).WithConfig("location", "westus3");
            var env = Environment(b, "aca");
            env.ConfigureInfrastructure((PulumiInfrastructure infra) => infra.GetResource("aca").Set("location", "East US"));
            Subnet(b, "first", 0).AddPrivateEndpoint(env);
        },
        ["container-apps-zone-name-from-configure-infrastructure"] = b =>
        {
            Stack(b).WithConfig("location", "westus3");
            var subnet = Subnet(b, "first", 0);
            subnet.AddPrivateEndpoint(Environment(b, "aca"));
            b.GetOrCreatePrivateDnsZone(ContainerApps, subnet.Resource.Parent)
                .ConfigureInfrastructure(infra => infra.PrivateDnsZone.Set("privateZoneName", ContainerApps));
        },
        ["container-apps-zone-used-elsewhere"] = b =>
        {
            // Something else depends on the zone: here a link for a network outside the AppHost, which may have an environment in eastus.
            Stack(b).WithConfig("location", "westus3");
            var subnet = Subnet(b, "first", 0);
            subnet.AddPrivateEndpoint(Environment(b, "aca"));
            b.GetOrCreatePrivateDnsZone(ContainerApps, subnet.Resource.Parent)
                .ConfigureInfrastructure(infra => infra.AddResource("hubLink", "azure-native:privatedns:VirtualNetworkLink")
                    .Set("resourceGroupName", "${firstRg.name}")
                    .Set("privateZoneName", infra.PrivateDnsZone.Ref("name"))
                    .Set("virtualNetworkLinkName", "hub")
                    .Set("location", "global")
                    .Set("registrationEnabled", false)
                    .Set("virtualNetwork.id", "/subscriptions/s/hub"));
        },
    };

    public static TheoryData<string> ShapeNames => [.. Shapes.Keys];

    [Theory]
    [MemberData(nameof(ShapeNames))]
    public async Task A_deployed_app_host_keeps_its_private_dns_resources(string shape)
    {
        var actual = PrivateDns(await PublishRunner.YamlAsync(Shapes[shape]));
        Assert.NotEmpty(actual);

        var file = Path.Combine(BaselineDirectory(), $"{shape}.yaml");
        if (System.Environment.GetEnvironmentVariable("UPDATE_PRIVATE_DNS_BASELINES") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, actual);
        }
        Assert.Equal((await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n"), actual);
    }

    /// <summary>The private DNS resources of the programs, as written.</summary>
    private static string PrivateDns(string yaml)
    {
        var blocks = new List<List<string>>();
        foreach (var line in yaml.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.Length > 0 && line[0] != ' ') blocks.Add([]); // A section, after which the next entry starts a block.
            else if (line.StartsWith("  ", StringComparison.Ordinal) && line.Length > 2 && line[2] != ' ') blocks.Add([line]);
            else if (blocks.Count > 0 && line.Length > 0) blocks[^1].Add(line);
        }
        return string.Concat(blocks
            .Where(b => b.Count > 1 && (b[1].Contains("azure-native:privatedns:", StringComparison.Ordinal) || b[1].Contains(":PrivateDnsZoneGroup", StringComparison.Ordinal)))
            .SelectMany(b => b).Select(l => l + "\n"));
    }

    private static string BaselineDirectory([CallerFilePath] string path = "") => Path.Combine(Path.GetDirectoryName(path)!, "PrivateDnsBaselines");

    private static IResourceBuilder<PulumiStackResource> Stack(IDistributedApplicationBuilder builder) => builder.AddPulumiStack("my-app", "dev");

    private static IResourceBuilder<AzureContainerAppEnvironmentResource> Environment(IDistributedApplicationBuilder builder, string name) =>
        builder.AddPulumiAzureContainerAppEnvironment(name, builder.Rg(name));

    private static IResourceBuilder<PulumiPrivateLinkTargetResource> Target(IDistributedApplicationBuilder builder, string name) =>
        builder.AddPulumiPrivateLinkTarget(name, $"/subscriptions/s/{name}", "blob", Blob);

    private static IResourceBuilder<PulumiSubnetResource> Subnet(IDistributedApplicationBuilder builder, string network, int index) =>
        builder.AddPulumiVirtualNetwork(network, builder.Rg(network), $"10.{index}.0.0/16").AddSubnet($"pe{index}", $"10.{index}.1.0/24");

    private static (IResourceBuilder<PulumiSubnetResource>, IResourceBuilder<PulumiSubnetResource>) SubnetsInOneGroup(IDistributedApplicationBuilder builder)
    {
        var rg = builder.AddPulumiAzureResourceGroup("networks");
        return (builder.AddPulumiVirtualNetwork("first", rg).AddSubnet("pe0", "10.0.1.0/24"),
            builder.AddPulumiVirtualNetwork("second", rg, "10.1.0.0/16").AddSubnet("pe1", "10.1.1.0/24"));
    }

    private static void OneResourceInTwoNetworks(IDistributedApplicationBuilder builder, IResourceBuilder<PulumiSubnetResource> first,
        IResourceBuilder<PulumiSubnetResource> second)
    {
        var shared = Target(builder, "shared");
        first.AddPrivateEndpoint(shared);
        second.AddPrivateEndpoint(Target(builder, "other"));
        second.AddPrivateEndpoint(shared);
    }
}
