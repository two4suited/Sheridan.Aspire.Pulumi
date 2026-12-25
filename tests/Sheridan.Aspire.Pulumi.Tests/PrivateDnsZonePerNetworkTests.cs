using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.ContainerRegistry;
using Sheridan.Aspire.Pulumi.Azure.Foundry;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>
/// Private DNS zones per network (#435) and the region of the Container Apps zone (#423). What must not change for deployed
/// AppHosts is in <see cref="PrivateDnsDeployedShapesTests"/>.
/// </summary>
public sealed class PrivateDnsZonePerNetworkTests
{
    private const string Blob = "privatelink.blob.core.windows.net";
    private const string Root = "privatelinkBlobCoreWindowsNet";
    private const string ContainerAppsZone = "privatelinkEastusAzurecontainerappsIo";

    [Fact]
    public async Task A_network_with_its_own_zones_registers_all_its_endpoints_there()
    {
        var (flat, warnings) = await PublishAsync(builder =>
        {
            var first = Subnet(builder, "first", 0);
            var second = Subnet(builder, "second", 1, own: true);
            var shared = Target(builder, "shared");
            first.AddPrivateEndpoint(shared);
            second.AddPrivateEndpoint(Target(builder, "other"));
            second.AddPrivateEndpoint(shared);
            Assert.Equal($"{Blob.Replace('.', '-')}-second", builder.GetOrCreatePrivateDnsZone(Blob, second.Resource.Parent).Resource.Name);
        });

        Assert.Empty(warnings);
        Assert.Equal(2, Count(flat, "type: azure-native:privatedns:PrivateZone "));
        Assert.Equal(2, Count(flat, "type: azure-native:privatedns:VirtualNetworkLink "));
        Assert.Contains("resourceGroupName: ${firstRg.name}", Definition(flat, Root));
        Assert.Contains($"VirtualNetworkLink::{Root}VnetLink", Definition(flat, $"{Root}firstVnetLink"));
        Assert.DoesNotContain("deleteBeforeReplace", Definition(flat, $"{Root}firstVnetLink"));
        Assert.Contains($"privateDnsZoneId: ${{{Root}.id}}", Definition(flat, "pe0SharedPeDnsGroup"));
        Assert.DoesNotContain("replaceOnChanges", Definition(flat, "pe0SharedPeDnsGroup"));

        Assert.Contains("resourceGroupName: ${secondRg.name}", Definition(flat, $"{Root}Second"));
        // A deployed network's link moves out of the shared zone.
        var link = Definition(flat, $"{Root}SecondsecondVnetLink");
        Assert.Contains($"VirtualNetworkLink::{Root}secondVnetLink", link);
        Assert.Contains("deleteBeforeReplace: true", link);
        foreach (var endpoint in new[] { "Other", "Shared" })
        {
            var group = Definition(flat, $"pe1{endpoint}PeDnsGroup");
            Assert.Contains($"privateDnsZoneId: ${{{Root}Second.id}}", group);
            Assert.Contains("replaceOnChanges: - privateDnsZoneConfigs", group);
            Assert.Contains("deleteBeforeReplace: true", group);
        }
    }

    [Fact]
    public async Task Own_zones_can_be_the_first_ones_of_the_model()
    {
        var (flat, _) = await PublishAsync(builder =>
        {
            var second = Subnet(builder, "second", 1, own: true);
            var shared = Target(builder, "shared");
            second.AddPrivateEndpoint(shared);
            Subnet(builder, "first", 0).AddPrivateEndpoint(shared);
        });

        Assert.Contains($"privateDnsZoneId: ${{{Root}Second.id}}", Definition(flat, "pe1SharedPeDnsGroup"));
        Assert.Contains($"privateDnsZoneId: ${{{Root}.id}}", Definition(flat, "pe0SharedPeDnsGroup"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Own_zones_in_the_group_of_the_shared_ones_need_another_group(bool otherGroup)
    {
        string? flat = null;
        var error = await Record.ExceptionAsync(async () => (flat, _) = await PublishAsync(builder =>
        {
            var rg = builder.AddPulumiAzureResourceGroup("networks");
            var first = builder.AddPulumiVirtualNetwork("first", rg);
            var second = builder.AddPulumiVirtualNetwork("second", rg, "10.1.0.0/16");
            if (otherGroup) second.WithOwnPrivateDnsZones(builder.AddPulumiAzureResourceGroup("dns"));
            else second.WithOwnPrivateDnsZones();
            var foundry = builder.AddPulumiFoundry("foundry", builder.Rg("ai"));
            first.AddSubnet("pe0", "10.0.1.0/24").AddPrivateEndpoint(foundry);
            second.AddSubnet("pe1", "10.1.1.0/24").AddPrivateEndpoint(foundry);
        }));

        if (!otherGroup)
        {
            Assert.NotNull(error);
            Assert.Contains("Pass another resource group to WithOwnPrivateDnsZones on 'second'", error.ToString());
            return;
        }
        Assert.Null(error);
        Assert.Equal(6, Count(flat!, "type: azure-native:privatedns:PrivateZone "));
        foreach (var zone in new[] { "Cognitiveservices", "Openai", "ServicesAi" })
        {
            Assert.Contains("resourceGroupName: ${dns.name}", Definition(flat!, $"privatelink{zone}AzureComSecond"));
            Assert.Contains($"privateDnsZoneId: ${{privatelink{zone}AzureComSecond.id}}", Definition(flat!, "pe1FoundryPeDnsGroup"));
        }
    }

    [Fact]
    public void A_linked_network_can_not_get_its_own_zones_any_more()
    {
        var builder = DistributedApplication.CreateBuilder();
        var subnet = Subnet(builder, "first", 0);
        subnet.AddPrivateEndpoint(Target(builder, "shared"));

        var error = Assert.Throws<InvalidOperationException>(() => builder.CreateResourceBuilder(subnet.Resource.Parent).WithOwnPrivateDnsZones());
        Assert.Contains("before AddPrivateEndpoint", error.Message);
    }

    [Fact]
    public void Long_names_of_own_zones_are_shortened()
    {
        var builder = DistributedApplication.CreateBuilder();
        var names = new[] { "a", "b" }.Select(suffix => builder.GetOrCreatePrivateDnsZone(Blob,
            builder.AddPulumiVirtualNetwork(new string('n', 60) + suffix, builder.Rg("rg")).WithOwnPrivateDnsZones().Resource).Resource.Name).ToList();

        Assert.Equal(2, names.Distinct().Count());
        Assert.All(names, name => Assert.InRange(name.Length, 1, 64));
    }

    [Fact]
    public async Task Endpoints_of_one_resource_in_a_shared_zone_are_warned_about()
    {
        var (_, warnings) = await PublishAsync(builder =>
        {
            var (first, second) = (Subnet(builder, "first", 0), Subnet(builder, "second", 1));
            var shared = Target(builder, "shared");
            first.AddPrivateEndpoint(shared);
            second.AddPrivateEndpoint(shared);
            second.AddPrivateEndpoint(Target(builder, "other"));
        });

        var warning = Assert.Single(warnings);
        Assert.Contains("'shared' has private endpoints in 'first' and 'second'", warning);
        Assert.Contains("WithOwnPrivateDnsZones on 'second'", warning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_sql_script_in_the_second_network_waits_for_that_networks_links(bool own)
    {
        var (flat, _) = await PublishAsync(builder =>
        {
            builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env"));
            var rg = builder.AddPulumiAzureResourceGroup("networks");
            var first = builder.AddPulumiVirtualNetwork("first", rg);
            var second = builder.AddPulumiVirtualNetwork("second", rg, "10.1.0.0/16");
            if (own) second.WithOwnPrivateDnsZones(builder.AddPulumiAzureResourceGroup("dns"));
            var sql = builder.AddPulumiSql("sql", builder.Rg("sql"));
            builder.AddContainer("api", "nginx").WithReference(sql.AddDatabase("db"));
            sql.WithAdminDeploymentScriptSubnet(second.AddSubnet("scripts", "10.1.2.0/29"));
            first.AddSubnet("pe0", "10.0.1.0/24").AddPrivateEndpoint(sql);
            second.AddSubnet("pe1", "10.1.1.0/24").AddPrivateEndpoint(sql);
        });

        // Everything that is waited for is in the program.
        var waited = System.Text.RegularExpressions.Regex.Matches(flat, @"- \$\{(\w+VnetLink)\}").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Equal(2, waited.Count);
        Assert.All(waited, link =>
        {
            Assert.EndsWith(own ? "SecondsecondVnetLink" : "NetsecondVnetLink", link);
            Definition(flat, link);
        });
    }

    [Theory]
    [InlineData("location")]
    [InlineData("my-app:location")]
    public async Task The_container_apps_zone_takes_the_location_of_the_stack_config(string key)
    {
        var (flat, warnings) = await PublishAsync(
            builder => Subnet(builder, "vnet", 0).AddPrivateEndpoint(Environment(builder, "aca")), stack => stack.WithConfig(key, "West US 3"));

        Assert.Empty(warnings);
        AssertZoneIsRenamed(flat, "westus3", "pe0AcaPeDnsGroup");
    }

    [Fact]
    public async Task The_container_apps_zone_takes_the_location_set_after_the_endpoint()
    {
        var (flat, warnings) = await PublishAsync(builder =>
        {
            var env = Environment(builder, "aca");
            Subnet(builder, "vnet", 0).AddPrivateEndpoint(env);
            env.WithLocation("westus3");
        });

        Assert.Empty(warnings);
        AssertZoneIsRenamed(flat, "westus3", "pe0AcaPeDnsGroup");
    }

    [Fact]
    public async Task Environments_in_one_other_region_share_the_renamed_zone()
    {
        var (flat, warnings) = await PublishAsync(builder =>
        {
            var subnet = Subnet(builder, "vnet", 0);
            subnet.AddPrivateEndpoint(Environment(builder, "one"));
            subnet.AddPrivateEndpoint(Environment(builder, "two"));
        }, stack => stack.WithConfig("location", "westus3"));

        Assert.Empty(warnings);
        AssertZoneIsRenamed(flat, "westus3", "pe0OnePeDnsGroup", "pe0TwoPeDnsGroup");
    }

    [Fact]
    public async Task An_environment_in_another_region_than_its_zone_is_warned_about()
    {
        var (flat, warnings) = await PublishAsync(builder =>
        {
            var subnet = Subnet(builder, "vnet", 0);
            var two = Environment(builder, "two");
            subnet.AddPrivateEndpoint(Environment(builder, "one"));
            subnet.AddPrivateEndpoint(two);
            two.WithLocation("westus3");
        });

        Assert.Contains("privateZoneName: privatelink.eastus.azurecontainerapps.io", Definition(flat, ContainerAppsZone));
        var warning = Assert.Single(warnings);
        Assert.Contains("'two' needs 'privatelink.westus3.azurecontainerapps.io'", warning);
        Assert.Contains("WithLocation", warning);
    }

    [Fact]
    public async Task A_zone_next_to_one_that_has_the_name_is_warned_about()
    {
        var (flat, warnings) = await PublishAsync(builder =>
        {
            var subnet = Subnet(builder, "vnet", 0);
            subnet.AddPrivateEndpoint(Environment(builder, "one").WithLocation("westus3"));
            subnet.AddPrivateEndpoint(Environment(builder, "two"));
        }, stack => stack.WithConfig("location", "westus3"));

        Assert.Equal(1, Count(flat, "privateZoneName: privatelink.westus3.azurecontainerapps.io"));
        Assert.Contains("'two' needs", Assert.Single(warnings));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("westeurope")]
    public async Task An_existing_environment_needs_a_location(string? location)
    {
        var (flat, warnings) = await PublishAsync(builder =>
        {
            var subnet = Subnet(builder, "vnet", 0);
            var acr = builder.AddPulumiAzureContainerRegistry("acr", builder.Rg("acr"));
            foreach (var (name, region) in new[] { ("one", location), ("two", location is null ? null : "northeurope") })
            {
                var env = Environment(builder, name).AsExisting(name, "shared-rg").WithAzureContainerRegistry(acr);
                if (region is not null) env.WithLocation(region);
                subnet.AddPrivateEndpoint(env);
            }
        }, stack => stack.WithConfig("location", "westus3"));

        Assert.DoesNotContain("privateZoneName: privatelink.westus3", flat);
        if (location is null)
        {
            Assert.Equal(2, warnings.Count);
            Assert.All(warnings, w => Assert.Contains("doesn't know", w));
        }
        else Assert.Empty(warnings);
    }

    private static void AssertZoneIsRenamed(string flat, string region, params string[] groups)
    {
        // The Pulumi name is the one deployments already have.
        Assert.Contains($"privateZoneName: privatelink.{region}.azurecontainerapps.io", Definition(flat, ContainerAppsZone));
        Assert.Equal(1, Count(flat, "type: azure-native:privatedns:PrivateZone "));
        foreach (var group in groups)
        {
            Assert.Contains("replaceOnChanges: - privateDnsZoneConfigs", Definition(flat, group));
            Assert.Contains("deleteBeforeReplace: true", Definition(flat, group));
        }
    }

    /// <summary>The program with its whitespace collapsed, and the warnings of the publish that are about private DNS.</summary>
    private static async Task<(string Flat, List<string> Warnings)> PublishAsync(
        Action<IDistributedApplicationBuilder> model, Action<IResourceBuilder<PulumiStackResource>>? configure = null)
    {
        var log = new WarningLog();
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.Services.AddSingleton<ILoggerProvider>(log);
            var stack = builder.AddPulumiStack("my-app", "dev");
            configure?.Invoke(stack);
            model(builder);
        });
        return (string.Join(' ', yaml.Replace("\"", "").Replace("'", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
            log.Warnings.Where(w => w.Contains("private DNS zone", StringComparison.Ordinal)).ToList());
    }

    private static IResourceBuilder<AzureContainerAppEnvironmentResource> Environment(IDistributedApplicationBuilder builder, string name) =>
        builder.AddPulumiAzureContainerAppEnvironment(name, builder.Rg(name));

    private static IResourceBuilder<PulumiPrivateLinkTargetResource> Target(IDistributedApplicationBuilder builder, string name) =>
        builder.AddPulumiPrivateLinkTarget(name, $"/subscriptions/s/{name}", "blob", Blob);

    private static IResourceBuilder<PulumiSubnetResource> Subnet(IDistributedApplicationBuilder builder, string name, int index, bool own = false)
    {
        var network = builder.AddPulumiVirtualNetwork(name, builder.Rg(name), $"10.{index}.0.0/16");
        if (own) network.WithOwnPrivateDnsZones();
        return network.AddSubnet($"pe{index}", $"10.{index}.1.0/24");
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    /// <summary>The definition of one Pulumi resource, up to the next one.</summary>
    private static string Definition(string flat, string id)
    {
        var start = flat.IndexOf($" {id}: type: ", StringComparison.Ordinal);
        Assert.True(start >= 0, $"no resource '{id}'");
        var end = System.Text.RegularExpressions.Regex.Match(flat[(start + id.Length + 8)..], @" \w+: type: azure-native:| outputs: ");
        return end.Success ? flat.Substring(start, id.Length + 8 + end.Index) : flat[start..];
    }

    private sealed class WarningLog : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Warnings { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;
        public void Dispose() { }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) Warnings.Enqueue(formatter(state, exception));
        }
    }
}
