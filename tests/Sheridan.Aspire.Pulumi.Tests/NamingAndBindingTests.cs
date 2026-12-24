using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.ApplicationInsights;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.EventHubs;
using Sheridan.Aspire.Pulumi.Azure.Functions;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.OperationalInsights;
using Sheridan.Aspire.Pulumi.Azure.ServiceBus;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Sheridan.Aspire.Pulumi.Provisioning;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Ids that collide, pinned names that nothing uses, and the connection settings of Azure Functions triggers.</summary>
public sealed class NamingAndBindingTests
{
    private static readonly string FunctionsPath = TestProjects.Create("Naming.Functions.csproj");

    private static async Task<string> ErrorAsync(Action<IDistributedApplicationBuilder> model)
    {
        var (_, error) = await PublishRunner.PublishAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            model(builder);
        });
        Assert.NotNull(error);
        return error.ToString();
    }

    private static Task<string> YamlAsync(Action<IDistributedApplicationBuilder> model) => PublishRunner.YamlAsync(builder =>
    {
        builder.AddPulumiStack("my-app", "dev");
        model(builder);
    });

    [Fact]
    public async Task Resources_with_the_same_id_fail_and_are_named()
    {
        var secondary = await ErrorAsync(b => { b.AddPulumiLogAnalyticsWorkspace("insights-law", b.Rg("insights-law")); b.AddPulumiApplicationInsights("insights", b.Rg("insights")); });
        Assert.Contains("'insightsLaw' is used twice", secondary);
        Assert.Contains("resource 'insights-law'", secondary);
        Assert.Contains("resource 'insights'", secondary);

        var children = await ErrorAsync(b =>
        {
            var bus = b.AddPulumiServiceBus("messaging", b.Rg("messaging"));
            bus.AddServiceBusQueue("orders-dlq");
            bus.AddServiceBusTopic("orders").AddServiceBusSubscription("dlq");
        });
        Assert.Contains("resource 'orders-dlq' (azure-native:servicebus:Queue 'orders-dlq')", children);
        Assert.Contains("resource 'dlq' (azure-native:servicebus:Subscription 'dlq')", children);

        var hubs = await ErrorAsync(b =>
        {
            var events = b.AddPulumiEventHubs("events", b.Rg("events"));
            events.AddHub("orders").AddConsumerGroup("v2");
            events.AddHub("ordersv2");
        });
        Assert.Contains("resource 'v2'", hubs);
        Assert.Contains("resource 'ordersv2'", hubs);

        var subnets = await ErrorAsync(b =>
        {
            var vnet = b.AddPulumiVirtualNetwork("vnet", b.Rg("vnet"));
            vnet.AddSubnet("front-end", "10.0.1.0/24");
            vnet.AddSubnet("frontEnd1", "10.0.2.0/24");
            vnet.AddSubnet("front-end1", "10.0.3.0/24");
        });
        Assert.Contains("resource 'frontEnd1'", subnets);
        Assert.Contains("resource 'front-end1'", subnets);
    }

    [Fact]
    public async Task Config_keys_belong_to_one_parameter()
    {
        void Vault(IDistributedApplicationBuilder b, string first, string second, bool firstHasValue = true)
        {
            var (p1, p2) = (b.AddParameter(first, firstHasValue ? "one" : "", secret: true),
                b.AddParameter(second, "two", secret: true));
            b.AddPulumiAzureKeyVault("vault", b.Rg("vault")).AddSecret("first", p1).AddSecret("second", p2);
            b.AddPulumiAzureKeyVault("other", b.Rg("other")).AddSecret("first", p1); // the same parameter again
        }
        Assert.Contains("config key 'api1Key' is used twice: by 'api1-key' and by 'api1Key'", await ErrorAsync(b => Vault(b, "api1-key", "api1Key")));
        Assert.Contains("'location' can't be passed", await ErrorAsync(b => Vault(b, "token", "location")));
        // A parameter with an empty value gets a config entry.
        Assert.Contains("'myKey' by the config entry of 'my-key' and by resource 'myKey'",
            await ErrorAsync(b => { Vault(b, "my-key", "token", firstHasValue: false); b.AddPulumiLogAnalyticsWorkspace("myKey", b.Rg("myKey")); }));
        Assert.Contains("other", await YamlAsync(b => Vault(b, "one", "two")));
    }

    [Fact]
    public async Task A_sql_rule_can_replace_the_default_one()
    {
        var yaml = await YamlAsync(b => b.AddPulumiAzureSqlServer("sql", b.Rg("sql")).WithFirewallRule("AllowAllAzureIps", "10.0.0.1", "10.0.0.2"));
        Assert.Contains("10.0.0.1", yaml);
        Assert.DoesNotContain("0.0.0.0", yaml.Replace("10.0.0.0", ""));
    }

    [Fact]
    public void Definitions_are_only_replaced_on_purpose()
    {
        var program = new PulumiProgram();
        Dictionary<string, object?> Definition(string name) => new() { ["type"] = "t", ["properties"] = new Dictionary<string, object?> { ["resourceName"] = name, ["list"] = new List<string> { "x" } } };
        program.Resources["a"] = Definition("one");
        program.Resources["a"] = Definition("one"); // the same
        Assert.Contains("t 'one' and by t 'two'", Assert.Throws<InvalidOperationException>(() => program.Resources["a"] = Definition("two")).Message);
        Assert.Throws<InvalidOperationException>(() => program.AddInfraResource("a", "t", Definition("two")));
        program.Resources.Replace("a", Definition("two"));
        using (program.BeginReplacing()) program.Resources["a"] = Definition("three");
        Assert.Throws<InvalidOperationException>(() => program.Resources["a"] = Definition("four"));
        Assert.Throws<InvalidOperationException>(() => new PulumiInfrastructure(program).AddResource("a", "t"));

        program.Configuration["a"] = new Dictionary<string, object?>();
        Assert.Contains("'a'", Assert.Throws<InvalidOperationException>(program.Complete).Message);
    }

    [Theory]
    [InlineData("api-key", "apiKey")]
    [InlineData("ApiKey", "apikey")]
    [InlineData("-", "--")]
    public void Secrets_that_share_an_id_or_a_name_are_rejected(string first, string second)
    {
        var builder = DistributedApplication.CreateBuilder();
        var vault = builder.AddPulumiAzureKeyVault("vault", builder.Rg("vault")).AddSecret(first, builder.AddParameter("p1", secret: true));
        Assert.Contains(first, Assert.Throws<ArgumentException>(() => vault.AddSecret(second, builder.AddParameter("p2", secret: true))).Message);
        vault.AddSecret("db-password", builder.AddParameter("p4", secret: true)).AddSecret("dbpassword", builder.AddParameter("p5", secret: true));
        vault.AddSecret("other", builder.AddParameter("p3", secret: true));
    }

    [Fact]
    public async Task A_pinned_name_is_used_or_fails()
    {
        var yaml = await YamlAsync(b =>
        {
            b.Rg("logs").WithAzureName(AzureNameKind.ResourceGroup, "pinned-rg");
            b.AddPulumiLogAnalyticsWorkspace("logs", b.Rg("logs")).WithAzureName(AzureNameKind.LogAnalyticsWorkspace, "pinned-law");
        });
        Assert.Contains("resourceGroupName: \"pinned-rg\"", yaml);
        Assert.Contains("workspaceName: \"pinned-law\"", yaml);

        var error = await ErrorAsync(b => b.AddPulumiLogAnalyticsWorkspace("logs", b.Rg("logs"))
            .WithAzureName(AzureNameKind.KeyVault, "notused-kv").WithAzureName(AzureNameKind.LogAnalyticsWorkspace, "pinned-law", "law"));
        Assert.Contains("WithAzureName on 'logs' pins a name that nothing uses: KeyVault ('notused-kv'), LogAnalyticsWorkspace with suffix \"law\" ('pinned-law')", error);
        Assert.Contains("it supports: LogAnalyticsWorkspace.", error);

        // The group's name is pinned on the group, not on a resource in it.
        Assert.Contains("ResourceGroup ('pinned-rg')", await ErrorAsync(b => b.AddPulumiLogAnalyticsWorkspace("logs", b.Rg("logs"))
            .WithAzureName(AzureNameKind.ResourceGroup, "pinned-rg")));
        Assert.Contains("KeyVault ('unused-kv')", await ErrorAsync(b => b.AddPulumiAzureResourceGroup("shared").WithAzureName(AzureNameKind.KeyVault, "unused-kv")));
    }

    [Fact]
    public async Task Functions_get_the_settings_of_identity_based_triggers()
    {
        IResourceBuilder<AzureFunctionsProjectResource> functions = null!;
        await YamlAsync(b =>
        {
            b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env"));
            var bus = b.AddPulumiServiceBus("bus", b.Rg("bus"));
            var hub = b.AddPulumiEventHubs("events", b.Rg("events")).AddHub("hub", "real-hub");
            var cosmos = b.AddPulumiAzureCosmosDB("cosmos", b.Rg("cosmos"));
            functions = b.AddPulumiAzureFunctionsProject("fn", b.Rg("fn"), FunctionsPath)
                .WithReference(bus)
                .WithReference(bus.AddServiceBusTopic("topic", "real-topic").AddServiceBusSubscription("sub", "real-sub"), connectionName: "orders")
                .WithReference(hub.AddConsumerGroup("group", "real-group"))
                .WithReference(cosmos)
                .WithReference(cosmos.AddCosmosDatabase("db", "real-db").AddContainer("items", "/id", "real-items"))
                .WithReference(b.AddPulumiAzureStorage("lake", b.Rg("lake")).AddDataLake("files"));
        });

        var context = new EnvironmentCallbackContext(new DistributedApplicationExecutionContext(DistributedApplicationOperation.Publish), functions.Resource);
        foreach (var a in functions.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>()) await a.Callback(context);
        string Text(object value) => value is IManifestExpressionProvider p ? p.ValueExpression : value.ToString()!;
        var env = context.EnvironmentVariables.ToDictionary(kv => kv.Key, kv => Text(kv.Value));

        Assert.EndsWith("busServiceBusEndpoint}", env["bus__fullyQualifiedNamespace"]);
        Assert.EndsWith("busServiceBusEndpoint}", env["orders__fullyQualifiedNamespace"]);
        Assert.Equal("real-topic", env["Aspire__Azure__Messaging__ServiceBus__orders__QueueOrTopicName"]);
        Assert.Equal("real-sub", env["Aspire__Azure__Messaging__ServiceBus__orders__SubscriptionName"]);
        Assert.EndsWith("eventsEventHubsEndpoint}", env["group__fullyQualifiedNamespace"]);
        Assert.Equal("real-hub", env["Aspire__Azure__Messaging__EventHubs__EventProcessorClient__group__EventHubName"]);
        Assert.Equal("real-group", env["Aspire__Azure__Messaging__EventHubs__EventProcessorClient__group__ConsumerGroup"]);
        Assert.EndsWith("cosmosConnectionString}", env["cosmos__accountEndpoint"]);
        Assert.EndsWith("cosmosConnectionString}", env["items__accountEndpoint"]);
        Assert.Equal("real-db", env["Aspire__Microsoft__Azure__Cosmos__items__DatabaseName"]);
        Assert.Equal("real-items", env["Aspire__Microsoft__EntityFrameworkCore__Cosmos__items__ContainerName"]);
        Assert.EndsWith("lakeDataLakeEndpoint}", env["files__dataLakeServiceUri"]);
        Assert.DoesNotContain(env.Keys, k => k.StartsWith("ConnectionStrings__", StringComparison.Ordinal));
    }
}
