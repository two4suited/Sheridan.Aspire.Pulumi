using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.AppConfiguration;
using Sheridan.Aspire.Pulumi.Azure.EventHubs;
using Sheridan.Aspire.Pulumi.Azure.SignalR;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Sheridan.Aspire.Pulumi.Azure.WebPubSub;
using Sheridan.Aspire.Pulumi.Azure.ApplicationInsights;
using Sheridan.Aspire.Pulumi.Azure;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.ContainerRegistry;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.CognitiveServices;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.FrontDoor;
using Sheridan.Aspire.Pulumi.Azure.Kusto;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.OperationalInsights;
using Sheridan.Aspire.Pulumi.Azure.PostgreSQL;
using Sheridan.Aspire.Pulumi.Azure.Search;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public sealed class ExistingResourceTests
{
    /// <summary>Publishes the model with an app <c>api</c> in a Container Apps environment and returns the program on one line, without quotes.</summary>
    private static async Task<string> GenerateAsync(Action<IDistributedApplicationBuilder, IResourceBuilder<ContainerResource>> model)
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env"));
            model(b, b.AddContainer("api", "nginx"));
        });
        return string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string Lookup(string id, string function, string nameArgument, string name = "shared", string rg = "shared-rg") =>
        $"{id}: fn::invoke: function: azure-native:{function} arguments: resourceGroupName: {rg} {nameArgument}: {name}";

    // The type of a resource that would be created; the lookup's function has 'get' before the type name.
    private static void AssertNotCreated(string yaml, string type) => Assert.DoesNotContain($"type: azure-native:{type} ", yaml);

    [Fact]
    public async Task CosmosDB_creates_databases_and_role_assignments_in_an_existing_account()
    {
        var yaml = await GenerateAsync((b, api) =>
        {
            var cosmos = b.AddPulumiCosmosDB("cosmos", b.Rg("cosmos")).AsExisting("shared", "shared-rg");
            cosmos.AddCosmosDatabase("db").AddContainer("items", "/id");
            api.WithReference(cosmos);
        });
        Assert.Contains(Lookup("cosmos", "cosmosdb:getDatabaseAccount", "accountName"), yaml);
        AssertNotCreated(yaml, "cosmosdb:DatabaseAccount");
        Assert.Contains("azure-native:cosmosdb:SqlResourceSqlDatabase", yaml);
        Assert.Contains("azure-native:cosmosdb:SqlResourceSqlContainer", yaml);
        Assert.Contains("azure-native:cosmosdb:SqlResourceSqlRoleAssignment", yaml);
        Assert.Contains("location: ${cosmos.location}", yaml);
    }

    [Fact]
    public async Task SQL_creates_databases_and_pools_in_the_region_of_an_existing_server()
    {
        var yaml = await GenerateAsync((b, api) =>
        {
            var sql = b.AddPulumiSql("sql", b.Rg("sql")).AsExisting("shared", "shared-rg");
            var pool = sql.AddElasticPool("pool");
            sql.AddDatabase("db");
            sql.AddDatabase("pooled").WithElasticPool(pool);
            api.WithReference(sql);
        });
        Assert.Contains(Lookup("sqlExisting", "sql:getServer", "serverName"), yaml);
        AssertNotCreated(yaml, "sql:Server");
        // The pool and both databases, and nothing in the stack's region.
        Assert.Equal(3, yaml.Split("location: ${sqlExisting.location}").Length - 1);
    }

    [Fact]
    public async Task PostgreSQL_creates_databases_but_no_firewall_rule_on_an_existing_server()
    {
        var yaml = await GenerateAsync((b, api) =>
        {
            var server = b.AddPulumiPostgreSQL("pg", b.Rg("pg")).PublishAsExisting("shared", "shared-rg");
            server.AddDatabase("db");
            api.WithReference(server);
        });
        Assert.Contains(Lookup("pg", "dbforpostgresql:getServer", "serverName"), yaml);
        AssertNotCreated(yaml, "dbforpostgresql:Server");
        Assert.DoesNotContain("azure-native:dbforpostgresql:FirewallRule", yaml);
        Assert.Contains("azure-native:dbforpostgresql:Database", yaml);
        Assert.Contains("azure-native:dbforpostgresql:Administrator", yaml);
    }

    [Fact]
    public async Task PostgreSQL_has_no_default_login_for_an_existing_server()
    {
        var yaml = await GenerateAsync((b, _) =>
            b.AddPulumiPostgreSQL("pg", b.Rg("pg")).WithPasswordAuthentication().AsExisting("shared", "shared-rg"));
        Assert.DoesNotContain("pgadmin", yaml);
        Assert.Contains("pgAdministratorLogin:", yaml);
    }

    [Fact]
    public async Task OpenAI_Search_and_Kusto_look_the_service_up_and_keep_children_and_roles()
    {
        var yaml = await GenerateAsync((b, api) =>
        {
            var openai = b.AddPulumiOpenAI("openai", b.Rg("openai")).AsExisting("shared", "shared-rg");
            openai.AddDeployment("chat", "gpt-4o", "2024-08-06");
            var search = b.AddPulumiSearch("search", b.Rg("search")).AsExisting("shared", "shared-rg");
            var kusto = b.AddPulumiKusto("kusto", b.Rg("kusto")).AsExisting("shared", "shared-rg");
            kusto.AddReadWriteDatabase("events");
            api.WithReference(openai).WithReference(search).WithReference(kusto);
        });
        Assert.Contains(Lookup("openai", "cognitiveservices:getAccount", "accountName"), yaml);
        AssertNotCreated(yaml, "cognitiveservices:Account");
        Assert.Contains("azure-native:cognitiveservices:Deployment", yaml);
        Assert.Contains(Lookup("search", "search:getService", "searchServiceName"), yaml);
        AssertNotCreated(yaml, "search:Service");
        Assert.Contains(Lookup("kusto", "kusto:getCluster", "clusterName"), yaml);
        AssertNotCreated(yaml, "kusto:Cluster");
        Assert.Contains("location: ${kusto.location}", yaml);
        Assert.Contains("azure-native:kusto:DatabasePrincipalAssignment", yaml);
        Assert.Contains("azure-native:authorization:RoleAssignment", yaml);
    }

    [Fact]
    public async Task ApplicationInsights_and_LogAnalytics_are_only_looked_up()
    {
        var yaml = await GenerateAsync((b, _) =>
        {
            b.AddPulumiApplicationInsights("insights", b.Rg("insights")).AsExisting("shared", "shared-rg");
            b.AddPulumiLogAnalyticsWorkspace("logs", b.Rg("logs")).AsExisting("shared", "shared-rg");
        });
        Assert.Contains(Lookup("insights", "applicationinsights:getComponent", "resourceName"), yaml);
        Assert.Contains(Lookup("logs", "operationalinsights:getWorkspace", "workspaceName"), yaml);
        Assert.DoesNotContain("azure-native:applicationinsights:Component", yaml);
        Assert.DoesNotContain("insightsLaw", yaml);
    }

    [Fact]
    public async Task ContainerApps_reads_the_keys_of_an_existing_workspace_in_its_own_group()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            var logs = b.AddPulumiLogAnalyticsWorkspace("logs", b.Rg("logs")).AsExisting("shared", "shared-rg");
            b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env")).WithAzureLogAnalyticsWorkspace(logs);
            b.AddContainer("api", "nginx");
        });
        var flat = string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("function: azure-native:operationalinsights:getSharedKeys arguments: resourceGroupName: shared-rg workspaceName: ${logs.name}", flat);
    }

    [Fact]
    public async Task FrontDoor_adds_its_endpoints_to_an_existing_profile()
    {
        var yaml = await GenerateAsync((b, api) =>
            b.AddPulumiFrontDoor("door", b.Rg("door")).AsExisting("shared", "shared-rg")
                .WithOrigin(api.WithHttpEndpoint().WithExternalHttpEndpoints()));
        Assert.Contains(Lookup("door", "cdn:getProfile", "profileName"), yaml);
        AssertNotCreated(yaml, "cdn:Profile");
        Assert.Contains("azure-native:cdn:AFDEndpoint", yaml);
        Assert.Contains("azure-native:cdn:Route", yaml);
    }

    [Fact]
    public async Task Network_resources_can_be_existing()
    {
        var yaml = await GenerateAsync((b, _) =>
        {
            var vnet = b.AddPulumiVirtualNetwork("vnet", b.Rg("vnet")).AsExisting("shared", "shared-rg");
            var nsg = b.AddPulumiNetworkSecurityGroup("nsg", b.Rg("nsg")).AsExisting("shared", "shared-rg");
            b.AddPulumiPublicIPAddress("pip", b.Rg("pip")).AsExisting("shared", "shared-rg");
            var nat = b.AddPulumiNatGateway("nat", b.Rg("nat")).AsExisting("shared", "shared-rg");
            b.AddPulumiNetworkSecurityPerimeter("nsp", b.Rg("nsp")).AsExisting("shared", "shared-rg");
            vnet.AddSubnet("apps", "10.0.1.0/24").WithNatGateway(nat).WithNetworkSecurityGroup(nsg);
        });
        Assert.Contains(Lookup("vnet", "network:getVirtualNetwork", "virtualNetworkName"), yaml);
        Assert.Contains(Lookup("nsg", "network:getNetworkSecurityGroup", "networkSecurityGroupName"), yaml);
        Assert.Contains(Lookup("pip", "network:getPublicIPAddress", "publicIpAddressName"), yaml);
        Assert.Contains(Lookup("nat", "network:getNatGateway", "natGatewayName"), yaml);
        Assert.Contains(Lookup("nsp", "network:getNetworkSecurityPerimeter", "networkSecurityPerimeterName"), yaml);
        foreach (var type in new[] { "VirtualNetwork", "NetworkSecurityGroup", "PublicIPAddress", "NatGateway", "NetworkSecurityPerimeter" })
            AssertNotCreated(yaml, $"network:{type}");
        Assert.Contains("azure-native:network:Subnet", yaml);
        Assert.Contains("azure-native:network:NspProfile", yaml);
        // The existing perimeter has that one already.
        Assert.DoesNotContain("defaultProfile", yaml);
    }

    [Fact]
    public void ConfigureInfrastructure_has_no_root_for_an_existing_resource()
    {
        var builder = DistributedApplication.CreateBuilder();
        var search = builder.AddPulumiSearch("search", builder.Rg("search")).AsExisting("shared", "shared-rg");
        var infrastructure = new PulumiSearchInfrastructure(new(new PulumiProgram()), search.Resource);
        Assert.Throws<InvalidOperationException>(() => infrastructure.SearchService);
    }

    // Publishing saves parameter values for the app, which later publishes read back: the names must not be shared with other tests.
    [Fact]
    public async Task Parameters_become_config_entries_with_their_values_as_defaults()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            b.Configuration["Parameters:existing-name-param"] = "shared-vault";
            var name = b.AddParameter("existing-name-param");
            var rg = b.AddParameter("unset-group-param");
            b.AddPulumiAzureKeyVault("kv", b.Rg("kv")).AsExisting(name, rg);
            var group = b.AddPulumiAzureResourceGroup("platform").AsExisting(b.AddParameter("platform-rg", "from-parameter"));
            b.AddPulumiStorage("storage", group).PublishAsExisting(name);
        });
        var flat = string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("existingNameParam: type: string default: shared-vault", flat);
        Assert.Contains("unsetGroupParam: type: string", flat);
        Assert.DoesNotContain("unsetGroupParam: type: string default", flat);
        Assert.Contains("platformRg: type: string default: from-parameter", flat);
        Assert.Contains(Lookup("kvExisting", "keyvault:getVault", "vaultName", "${existingNameParam}", "${unsetGroupParam}"), flat);
        Assert.Contains(Lookup("storage", "storage:getStorageAccount", "accountName", "${existingNameParam}", "${platformRg}"), flat);
    }

    [Fact]
    public async Task A_secret_parameter_is_not_written_to_the_program()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            b.Configuration["Parameters:hidden-name-param"] = "hidden-vault";
            b.AddPulumiAzureKeyVault("kv", b.Rg("kv")).AsExisting(b.AddParameter("hidden-name-param", secret: true), b.AddParameter("hidden-group-param", "shared-rg"));
        });
        Assert.DoesNotContain("hidden-vault", yaml);
        Assert.Contains("aspireSecrethiddenNameParam", yaml);
    }

    [Fact]
    public async Task The_last_call_wins_and_leaves_no_config_entry_of_an_earlier_one()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            var group = b.AddPulumiAzureResourceGroup("platform").AsExisting(b.AddParameter("replaced-platform")).AsExisting("literal-rg");
            b.AddPulumiAzureKeyVault("kv", group)
                .AsExisting(b.AddParameter("replaced-name"), b.AddParameter("replaced-group"))
                .AsExisting("shared");
        });
        Assert.DoesNotContain("replaced", yaml);
        var flat = string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(Lookup("kvExisting", "keyvault:getVault", "vaultName", rg: "literal-rg"), flat);
    }

    [Fact]
    public async Task A_group_named_by_a_parameter_declares_it_for_its_own_callbacks()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            var group = b.AddPulumiAzureResourceGroup("platform").AsExisting(b.AddParameter("callback-group", "shared-rg"));
            Provisioning.PulumiInfrastructureExtensions.ConfigureInfrastructure(group, infra => infra.Program.Outputs["groupName"] = group.Resource.NameExpression);
        });
        Assert.Contains("callbackGroup:", yaml);
        Assert.Contains("shared-rg", yaml);
    }

    [Fact]
    public async Task A_role_in_another_stack_reads_the_group_parameter_of_the_existing_resource_through_that_stack()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            var data = b.AddPulumiStack("data", "dev");
            var apps = b.AddPulumiStack("apps", "dev");
            var cosmos = b.AddPulumiCosmosDB("cosmos", b.Rg("cosmos")).WithPulumiStack(data)
                .AsExisting(b.AddParameter("xs-account", "shared"), b.AddParameter("xs-group", "shared-rg"));
            var env = b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env")).WithPulumiStack(apps);
            b.AddContainer("web", "nginx").WithComputeEnvironment(env).WithReference(cosmos);
        });
        Assert.Contains("xs_xsGroup: \"${xsGroup}\"", yaml);
        Assert.Contains("${stackRefdata.outputs[\\\"xs_xsGroup\\\"]}", yaml);
    }

    /// <summary>
    /// Everything as existing at once: none of the shared resources may be in the program, where Pulumi would own it, and
    /// <c>dependsOn</c>, <c>deletedWith</c> and <c>parent</c> may only name resources, since a lookup is a variable.
    /// </summary>
    [Fact]
    public async Task No_existing_resource_is_owned_by_the_stack()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            const string n = "shared", g = "shared-rg";
            var registry = b.AddPulumiAzureContainerRegistry("acr", b.Rg("acr")).AsExisting(n, g);
            var logs = b.AddPulumiLogAnalyticsWorkspace("logs", b.Rg("logs")).AsExisting(n, g);
            b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env")).WithAzureContainerRegistry(registry).AsExisting(n, g);
            b.AddPulumiApplicationInsights("insights", b.Rg("insights")).AsExisting(n, g);
            var api = b.AddContainer("api", "nginx").WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints();
            var vnet = b.AddPulumiVirtualNetwork("vnet", b.Rg("vnet")).AsExisting(n, g);
            var endpoints = vnet.AddSubnet("endpoints", "10.0.1.0/24");
            var cosmos = b.AddPulumiCosmosDB("cosmos", b.Rg("cosmos")).WithAccessKeyAuthentication().AsExisting(n, g);
            cosmos.AddCosmosDatabase("cosmosdb").AddContainer("items", "/id");
            var pg = b.AddPulumiPostgreSQL("pg", b.Rg("pg")).AsExisting(n, g);
            pg.AddDatabase("pgdb");
            var search = b.AddPulumiSearch("search", b.Rg("search")).AsExisting(n, g);
            var openai = b.AddPulumiOpenAI("openai", b.Rg("openai")).AsExisting(n, g);
            openai.AddDeployment("chat", "gpt-4o", "2024-08-06");
            openai.AddDeployment("mini", "gpt-4o-mini", "2024-07-18");
            var kusto = b.AddPulumiKusto("kusto", b.Rg("kusto")).AsExisting(n, g);
            kusto.AddReadWriteDatabase("events");
            var vault = b.AddPulumiAzureKeyVault("kv", b.Rg("kv")).AsExisting(n, g);
            vault.AddSecret("token", b.AddParameter("owned-token", "0123456789", secret: true));
            var storage = b.AddPulumiStorage("storage", b.Rg("storage")).AsExisting(n, g);
            var bus = b.AddPulumiEventHubs("hubs", b.Rg("hubs")).AsExisting(n, g);
            bus.AddHub("hub");
            b.AddPulumiFrontDoor("door", b.Rg("door")).AsExisting(n, g).WithOrigin(api);
            endpoints.AddPrivateEndpoint(cosmos);
            endpoints.AddPrivateEndpoint(pg);
            endpoints.AddPrivateEndpoint(search);
            endpoints.AddPrivateEndpoint(openai);
            endpoints.AddPrivateEndpoint(vault);
            api.WithReference(cosmos).WithReference(pg).WithReference(search).WithReference(openai).WithReference(kusto)
                .WithReference(vault).WithReference(storage.AddBlobs("blobs")).WithReference(bus);
        });

        foreach (var type in new[]
        {
            "containerregistry:Registry", "operationalinsights:Workspace", "app:ManagedEnvironment", "applicationinsights:Component",
            "network:VirtualNetwork", "cosmosdb:DatabaseAccount", "dbforpostgresql:Server", "search:Service", "cognitiveservices:Account",
            "kusto:Cluster", "storage:StorageAccount", "eventhub:Namespace", "cdn:Profile",
        })
            Assert.DoesNotMatch($@"type: ""?azure-native:{type}""?\s", yaml);

        var program = (Dictionary<object, object>)new YamlDotNet.Serialization.DeserializerBuilder().Build().Deserialize(yaml)!;
        var resources = (Dictionary<object, object>)program["resources"];
        foreach (var (id, value) in resources)
        {
            if (!((Dictionary<object, object>)value).TryGetValue("options", out var options)) continue;
            foreach (var option in ((Dictionary<object, object>)options).Where(o => o.Key is "dependsOn" or "deletedWith" or "parent"))
                foreach (var target in option.Value as List<object> ?? [option.Value])
                    Assert.True(resources.ContainsKey($"{target}"[2..^1]), $"'{id}' has {option.Key} {target}, which is not a resource.");
        }
    }

    private static async Task<string?> ConnectionStringAsync(IResourceWithConnectionString resource) =>
        await resource.ConnectionStringExpression.GetValueAsync(CancellationToken.None);

    [Fact]
    public async Task RunAsExisting_builds_connection_strings_from_the_name()
    {
        var b = DistributedApplication.CreateBuilder();
        var vault = b.AddPulumiAzureKeyVault("kv", b.Rg("kv")).RunAsExisting("myvault");
        Assert.Equal("https://myvault.vault.azure.net/", await ConnectionStringAsync(vault.Resource));
        Assert.Equal("https://myvault.vault.azure.net/secrets/key", await ((IValueProvider)vault.GetSecret("key")).GetValueAsync(CancellationToken.None));

        var cosmos = b.AddPulumiCosmosDB("cosmos", b.Rg("cosmos")).RunAsExisting("acct");
        var db = cosmos.AddCosmosDatabase("db");
        Assert.Equal("https://acct.documents.azure.com:443/", await ConnectionStringAsync(cosmos.Resource));
        Assert.Equal("AccountEndpoint=https://acct.documents.azure.com:443/;Database=db;", await ConnectionStringAsync(db.Resource));

        var events = b.AddPulumiEventHubs("events", b.Rg("events")).RunAsExisting("ns");
        var hub = events.AddHub("hub");
        Assert.Equal("Endpoint=https://ns.servicebus.windows.net:443/;EntityPath=hub", await ConnectionStringAsync(hub.Resource));

        var functions = new Dictionary<string, object>();
        ((IPulumiFunctionsBindingSource)hub.Resource).ApplyFunctionsConfiguration(functions, "hub");
        Assert.Equal("https://ns.servicebus.windows.net:443/",
            await ((ReferenceExpression)functions["hub__fullyQualifiedNamespace"]).GetValueAsync(CancellationToken.None));

        Assert.Equal("https://store.azconfig.io", await ConnectionStringAsync(b.AddPulumiAppConfiguration("cfg", b.Rg("cfg")).RunAsExisting("store").Resource));
        Assert.Equal("Endpoint=https://sr.service.signalr.net;AuthType=azure", await ConnectionStringAsync(b.AddPulumiSignalR("sr", b.Rg("sr")).RunAsExisting("sr").Resource));
        Assert.Equal("Endpoint=https://wps.webpubsub.azure.com", await ConnectionStringAsync(b.AddPulumiWebPubSub("wps", b.Rg("wps")).RunAsExisting("wps").Resource));
        Assert.Equal("Endpoint=https://find.search.windows.net", await ConnectionStringAsync(b.AddPulumiSearch("search", b.Rg("search")).RunAsExisting("find").Resource));
        Assert.StartsWith("Server=tcp:srv.database.windows.net,1433;", await ConnectionStringAsync(b.AddPulumiSql("sql", b.Rg("sql")).RunAsExisting("srv").Resource));
        Assert.Equal("Host=pg1.postgres.database.azure.com", await ConnectionStringAsync(b.AddPulumiPostgreSQL("pg", b.Rg("pg")).RunAsExisting("pg1").Resource));
        Assert.Equal("cache.redis.cache.windows.net,ssl=true", await ConnectionStringAsync(b.AddPulumiAzureRedis("redis", b.Rg("redis")).RunAsExisting("cache").Resource));
    }

    [Fact]
    public async Task RunAsExisting_takes_a_host_name_a_url_or_a_parameter()
    {
        var b = DistributedApplication.CreateBuilder();
        Assert.Equal("https://v.vault.azure.cn/", await ConnectionStringAsync(b.AddPulumiAzureKeyVault("a", b.Rg("a")).RunAsExisting("https://v.vault.azure.cn/").Resource));
        Assert.Equal("https://v.vault.azure.cn/", await ConnectionStringAsync(b.AddPulumiAzureKeyVault("b", b.Rg("b")).RunAsExisting("v.vault.azure.cn").Resource));
        Assert.Equal("https://named.vault.azure.net/", await ConnectionStringAsync(
            b.AddPulumiAzureKeyVault("c", b.Rg("c")).RunAsExisting(b.AddParameter("vault", "named"), b.AddParameter("group", "rg")).Resource));
    }

    [Fact]
    public void RunAsExisting_does_nothing_when_publishing()
    {
        var b = DistributedApplication.CreateBuilder(["--operation", "publish", "--output-path", Path.GetTempPath()]);
        Assert.Null(b.AddPulumiAzureKeyVault("kv", b.Rg("kv")).RunAsExisting("v").Resource.RunAsExistingHost);
    }

    [Fact]
    public void RunAsExisting_rejects_what_the_name_cannot_give()
    {
        var b = DistributedApplication.CreateBuilder();
        Assert.Throws<InvalidOperationException>(() => b.AddPulumiCosmosDB("c", b.Rg("c")).WithAccessKeyAuthentication().RunAsExisting("x"));
        Assert.Throws<InvalidOperationException>(() => b.AddPulumiPostgreSQL("p", b.Rg("p")).WithPasswordAuthentication().RunAsExisting("x"));
        Assert.Throws<InvalidOperationException>(() => b.AddPulumiPostgreSQL("p2", b.Rg("p2")).RunAsContainer().RunAsExisting("x"));
        Assert.Throws<InvalidOperationException>(() => b.AddPulumiPostgreSQL("p3", b.Rg("p3")).RunAsExisting("x").RunAsContainer());
        Assert.Throws<InvalidOperationException>(() => b.AddPulumiCosmosDB("c2", b.Rg("c2")).RunAsExisting("x").RunAsEmulator());
        Assert.Throws<InvalidOperationException>(() => b.AddPulumiAzureKeyVault("kv", b.Rg("kv")).RunAsExisting("x").RunAsExisting("y"));
    }
}
