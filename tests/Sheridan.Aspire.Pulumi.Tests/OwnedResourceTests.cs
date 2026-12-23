using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.EventHubs;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.PostgreSQL;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Sheridan.Aspire.Pulumi.Provisioning;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>The collections of a <c>ConfigureInfrastructure</c> root hold only the configured resource's own children.</summary>
public sealed class OwnedResourceTests
{
    // In each test the two resources' names share a prefix, and the one configured is added last, when the other's resources are already there.
    private static async Task<Dictionary<string, string[]>> CollectAsync(Action<IDistributedApplicationBuilder, Action<string, IEnumerable<PulumiResourceNode>>> model)
    {
        var seen = new Dictionary<string, string[]>();
        await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            model(builder, (key, nodes) => seen[key] = [.. nodes.Select(n => n.Id)]);
        });
        return seen;
    }

    [Fact]
    public async Task Cosmos_databases_and_containers()
    {
        var seen = await CollectAsync((builder, see) =>
        {
            builder.AddPulumiCosmosDB("db").AddCosmosDatabase("one").AddContainer("first", "/id");
            var other = builder.AddPulumiCosmosDB("db2");
            other.AddCosmosDatabase("two").AddContainer("second", "/id");
            other.ConfigureInfrastructure(i =>
            {
                see("databases", i.Databases);
                see("containers", i.Containers);
            });
        });

        Assert.Equal(["db2two"], seen["databases"]);
        Assert.Equal(["db2twosecond"], seen["containers"]);
    }

    [Fact]
    public async Task Postgres_databases_and_firewall_rules()
    {
        var seen = await CollectAsync((builder, see) =>
        {
            var later = builder.AddPulumiAzurePostgresFlexibleServer("pgvector");
            later.AddDatabase("vectors");
            var pg = builder.AddPulumiAzurePostgresFlexibleServer("pg");
            pg.AddDatabase("app");
            pg.ConfigureInfrastructure(i =>
            {
                see("databases", i.Databases);
                see("rules", i.FirewallRules);
            });
        });

        Assert.Equal(["pgapp"], seen["databases"]);
        Assert.Equal(["pgFirewallRuleAllowAllAzureIps"], seen["rules"]);
    }

    [Fact]
    public async Task Event_hubs_and_consumer_groups()
    {
        var seen = await CollectAsync((builder, see) =>
        {
            builder.AddPulumiEventHubs("events").AddHub("orders").AddConsumerGroup("audit");
            var other = builder.AddPulumiEventHubs("events2");
            other.AddHub("bills").AddConsumerGroup("tax");
            other.ConfigureInfrastructure(i =>
            {
                see("hubs", i.EventHubs);
                see("groups", i.ConsumerGroups);
            });
        });

        Assert.Equal(["events2bills"], seen["hubs"]);
        Assert.Equal(["events2billstax"], seen["groups"]);
    }

    [Fact]
    public async Task Security_group_rules()
    {
        var seen = await CollectAsync((builder, see) =>
        {
            builder.AddPulumiNetworkSecurityGroup("webApi").WithSecurityRule(Rule("https"));
            var web = builder.AddPulumiNetworkSecurityGroup("web").WithSecurityRule(Rule("http"));
            web.ConfigureInfrastructure(i => see("rules", i.SecurityRules));
        });

        Assert.Equal(["webhttp"], seen["rules"]);

        static AzureSecurityRule Rule(string name) =>
            new() { Name = name, Priority = 100, Direction = SecurityRuleDirection.Inbound, Access = SecurityRuleAccess.Allow };
    }

    [Fact]
    public async Task Perimeter_access_rules()
    {
        var seen = await CollectAsync((builder, see) =>
        {
            builder.AddPulumiNetworkSecurityPerimeter("nspA").WithAccessRule(Rule("office"));
            var b = builder.AddPulumiNetworkSecurityPerimeter("nspB").WithAccessRule(Rule("home"));
            b.ConfigureInfrastructure(i => see("rules", i.AccessRules));
        });

        Assert.Equal(["nspBProfilehome"], seen["rules"]);

        static AzureNspAccessRule Rule(string name)
        {
            var rule = new AzureNspAccessRule { Name = name, Direction = NetworkSecurityPerimeterAccessRuleDirection.Inbound };
            rule.AddressPrefixes.Add("10.0.0.0/24");
            return rule;
        }
    }

    [Fact]
    public async Task Perimeter_associations()
    {
        var seen = await CollectAsync((builder, see) =>
        {
            var a = builder.AddPulumiNetworkSecurityPerimeter("nspA");
            var b = builder.AddPulumiNetworkSecurityPerimeter("nspB");
            builder.AddPulumiStorage("first").WithNetworkSecurityPerimeter(a);
            builder.AddPulumiStorage("second").WithNetworkSecurityPerimeter(b);
            b.ConfigureInfrastructure(i => see("associations", i.Associations));
        });

        Assert.Single(seen["associations"]);
        Assert.StartsWith("nspB", seen["associations"][0]);
    }

    [Fact]
    public async Task Key_vault_secrets()
    {
        var seen = await CollectAsync((builder, see) =>
        {
            builder.Configuration["Parameters:one"] = "1";
            builder.Configuration["Parameters:two"] = "2";
            builder.AddPulumiAzureKeyVault("kvSecretX").AddSecret("first", builder.AddParameter("one", secret: true));
            var kv = builder.AddPulumiAzureKeyVault("kv");
            kv.AddSecret("second", builder.AddParameter("two", secret: true));
            kv.ConfigureInfrastructure(i => see("secrets", i.Secrets));
        });

        Assert.Equal(["kvSecretsecond"], seen["secrets"]);
    }

    [Fact]
    public async Task A_child_removed_by_a_callback_is_left_out()
    {
        var seen = await CollectAsync((builder, see) =>
        {
            var pg = builder.AddPulumiAzurePostgresFlexibleServer("pg");
            pg.ConfigureInfrastructure(i =>
            {
                i.Program.Resources.Remove("pgFirewallRuleAllowAllAzureIps");
                see("rules", i.FirewallRules);
            });
        });

        Assert.Empty(seen["rules"]);
    }
}
