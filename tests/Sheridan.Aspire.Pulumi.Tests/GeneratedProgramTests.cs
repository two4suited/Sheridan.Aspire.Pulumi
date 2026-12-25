using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.ApiManagement;
using Sheridan.Aspire.Pulumi.Azure.AppConfiguration;
using Sheridan.Aspire.Pulumi.Azure.WebPubSub;
using Sheridan.Aspire.Pulumi.Azure.Sandboxes;
using Sheridan.Aspire.Pulumi.Azure.ConnectorNamespace;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.ApplicationInsights;
using Sheridan.Aspire.Pulumi.Azure.CognitiveServices;
using Sheridan.Aspire.Pulumi.Azure.ContainerRegistry;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.EventHubs;
using Sheridan.Aspire.Pulumi.Azure.Foundry;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Kusto;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.OperationalInsights;
using Sheridan.Aspire.Pulumi.Azure.PostgreSQL;
using Sheridan.Aspire.Pulumi.Azure.Redis;
using Sheridan.Aspire.Pulumi.Azure.Search;
using Sheridan.Aspire.Pulumi.Azure.ServiceBus;
using Sheridan.Aspire.Pulumi.Azure.SignalR;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>
/// What each package generates: resource types, key properties, role assignments and outputs, in new and existing mode and for each kind of
/// authentication. <see cref="PublishRunner"/> checks every program against the azure-native schema as well.
/// </summary>
public sealed class GeneratedProgramTests
{
    /// <summary>
    /// Publishes the model with an app <c>api</c> in a Container Apps environment <c>env</c>, and checks that the program has each fragment.
    /// Fragments are written as YAML on one line without quotes.
    /// </summary>
    private static async Task<string> GeneratesAsync(Func<IDistributedApplicationBuilder, IResourceBuilder<ContainerResource>, object?> model, params string[] fragments)
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env"));
            model(b, b.AddContainer("api", "nginx"));
        });
        var flat = string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        foreach (var fragment in fragments) Assert.Contains(fragment, flat);
        return flat;
    }

    private static string Role(string id, string role, string scope) =>
        $"{id}: type: azure-native:authorization:RoleAssignment properties: principalId: ${{envIdentity.principalId}} " +
        $"roleDefinitionId: /subscriptions/${{clientConfig.subscriptionId}}/providers/Microsoft.Authorization/roleDefinitions/{role} scope: ${{{scope}.id}} principalType: ServicePrincipal";

    [Fact]
    public Task ServiceBus() => GeneratesAsync((b, api) =>
        {
            var bus = b.AddPulumiServiceBus("bus", b.Rg("bus"));
            bus.AddServiceBusQueue("orders", "real-orders").WithProperties(q => q.MaxDeliveryCount = 5);
            bus.AddServiceBusTopic("events").AddServiceBusSubscription("audit")
                .WithProperties(s => s.Rules.Add(new("high") { CorrelationFilter = new() { Subject = "alarm" } }));
            return api.WithReference(bus);
        },
        "bus: type: azure-native:servicebus:Namespace",
        "disableLocalAuth: true",
        "busOrders: type: azure-native:servicebus:Queue properties: queueName: real-orders maxDeliveryCount: 5",
        "busEvents: type: azure-native:servicebus:Topic properties: topicName: events",
        "busEventsAudit: type: azure-native:servicebus:Subscription properties: subscriptionName: audit",
        // The filter type is the correlation filter by default, as upstream; with SqlFilter the filter would be ignored.
        "busEventsAuditHigh: type: azure-native:servicebus:Rule properties: ruleName: high filterType: CorrelationFilter correlationFilter: label: alarm",
        Role("busenvAzureServiceBusDataOwner", "090c5cfd-751d-490a-894a-3ce6f1109419", "bus"),
        "busServiceBusEndpoint: ${bus.serviceBusEndpoint}");

    // As upstream, so that the data protection keys of a .NET app outlive its replicas; a container that is not a .NET app has none.
    [Fact]
    public Task Container_Apps_keeps_the_data_protection_keys_of_a_dotnet_app() => GeneratesAsync(
        (b, _) => b.AddDotnetProject("web", TestProjects.Create("Web.Api.csproj")).WithHttpEndpoint(),
        "runtime: dotnet: autoConfigureDataProtection: true");

    [Fact]
    public async Task Container_Apps_sets_no_runtime_for_a_container() =>
        Assert.DoesNotContain("autoConfigureDataProtection", await GeneratesAsync((_, api) => api));

    // The value needs the deployed component, so the published program doesn't hold it yet: only the variable's name is checked.
    [Fact]
    public async Task ApplicationInsights_is_referenced_by_the_variable_its_sdks_read()
    {
        var builder = DistributedApplication.CreateBuilder();
        var api = builder.AddContainer("api", "nginx").WithReference(builder.AddPulumiApplicationInsights("insights", builder.Rg("insights")));

        var variables = new Dictionary<string, object>();
        var context = new EnvironmentCallbackContext(builder.ExecutionContext, api.Resource, variables);
        foreach (var callback in api.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>()) await callback.Callback(context);

        Assert.Equal(["APPLICATIONINSIGHTS_CONNECTION_STRING"], variables.Keys);
    }

    [Fact]
    public async Task ServiceBus_existing()
    {
        var yaml = await GeneratesAsync((b, api) => api.WithReference(b.AddPulumiServiceBus("bus", b.Rg("bus")).PublishAsExisting("shared-bus", "shared-rg")),
            "function: azure-native:servicebus:getNamespace",
            Role("busenvAzureServiceBusDataOwner", "090c5cfd-751d-490a-894a-3ce6f1109419", "bus"));
        Assert.DoesNotContain("azure-native:servicebus:Namespace", yaml);
    }

    private static void ConnectorNamespace(IDistributedApplicationBuilder b, bool existingGateway, Action<PulumiConnectorNamespaceInfrastructure>? configure = null)
    {
        const string owner = "11111111-1111-1111-1111-111111111111";
        b.AddPulumiStack("my-app", "dev");
        var gateway = b.AddPulumiAzureConnectorNamespace("gateway", b.Rg("gateway"));
        if (existingGateway) gateway.PublishAsExisting("shared", "shared-rg");
        var office = gateway.AddConnection("office", "office365").WithAccessPolicy("owner", new() { ObjectId = owner, TenantId = owner })
            .WithIdentityAccessPolicy("app", b.AddPulumiAzureUserAssignedIdentity("caller", b.Rg("caller")));
        var theirs = gateway.AddConnection("theirs", "office365").AsExisting();
        gateway.AddMcpServerConfig("mail").WithConnector("office365", office, new() { Operations = [new() { Name = "SendEmail" }] })
            .WithAccessPolicy("owner", new() { ObjectId = owner, TenantId = owner, PrincipalType = AzureConnectorNamespaceMcpAccessPolicyPrincipalType.User });
        gateway.AddMcpServerConfig("shared").WithConnector("office365", theirs, new() { Operations = [new() { Name = "SendEmail" }] })
            .WithAccessPolicy("owner", new() { ObjectId = owner, TenantId = owner, PrincipalType = AzureConnectorNamespaceMcpAccessPolicyPrincipalType.User });
        gateway.AddMcpServerConfig("kept").AsExisting();
        if (configure is not null) gateway.ConfigureInfrastructure(configure);
    }

    // An ARM deployment keeps its resources when it is deleted, so each one has to be a resource of the stack (#584).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectorNamespace_resources_are_deleted_with_the_stack(bool existingGateway)
    {
        List<string> children = [];
        var yaml = await PublishRunner.YamlAsync(b => ConnectorNamespace(b, existingGateway, i => children.AddRange(i.Children.Select(c => c.Id))));
        var flat = string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(
            ["gatewayConnectionOffice", "gatewayConnectionOfficeAccessOwner", "gatewayConnectionOfficeAccessApp",
             "gatewayMcpMail", "gatewayMcpMailAccess11111111111111111111111111111111", "gatewayMcpShared", "gatewayMcpSharedAccess11111111111111111111111111111111"],
            children);
        foreach (var id in children) Assert.Contains($"{id}: type: azure-native:resources:Resource ", flat);
        // Every child is in the region of the gateway: azure-native would send that of the resource group.
        var region = existingGateway ? "${gateway.properties.outputs.location.value}" : "${location}";
        Assert.Equal(children.Count + (existingGateway ? 0 : 1), flat.Split($"apiVersion: 2026-05-01-preview location: {region} ").Length - 1);
        // What is marked existing is not in the program, so the stack never deletes it.
        Assert.DoesNotContain("resourceName: theirs", flat);
        Assert.DoesNotContain("resourceName: kept", flat);
        Assert.Contains("objectId: ${caller.principalId} tenantId: ${caller.tenantId}", flat);
        Assert.Contains("dependsOn: - ${gatewayConnectionOffice}", flat.Replace("- ${gateway} ", ""));
        if (existingGateway)
        {
            Assert.DoesNotContain("resourceType: connectorGateways", flat);
            Assert.DoesNotContain("${gateway}", flat);
            Assert.Contains("parentResourcePath: connectorGateways/shared resourceType: connections resourceName: office", flat);
            // ARM refuses a template without 'resources'.
            Assert.Contains("resources: [] outputs:", flat);
        }
        else
        {
            Assert.DoesNotContain("azure-native:resources:Deployment", flat);
            Assert.Contains("resourceType: connectorGateways", flat);
            Assert.Contains("dependsOn: - ${gateway}", flat);
            Assert.Contains("gatewayPrincipalId: ${gateway.identity.principalId}", flat);
        }
    }

    [Fact]
    public async Task ConnectorNamespace_ConfigureInfrastructure_reaches_the_gateway()
    {
        var yaml = await PublishRunner.YamlAsync(b => ConnectorNamespace(b, existingGateway: false, i => i.Gateway.Set("tags.team", "mail")));
        Assert.Contains("team: mail", yaml.Replace("\"", ""));
    }

    [Fact]
    public async Task ConnectorNamespace_existing_gateway_may_have_no_identity()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            b.AddPulumiAzureConnectorNamespace("gateway", b.Rg("gateway")).PublishAsExisting("shared", "shared-rg");
        });
        foreach (var property in new[] { "principalId", "tenantId" })
            Assert.Contains($"'identity'), '{property}'), '')]", yaml);
        Assert.DoesNotContain(".identity.principalId", yaml);
    }

    [Fact]
    public Task EventHubs() => GeneratesAsync((b, api) =>
        {
            var events = b.AddPulumiEventHubs("events", b.Rg("events"));
            events.AddHub("telemetry").WithProperties(h => h.PartitionCount = 4).AddConsumerGroup("group", "real-group");
            return api.WithReference(events);
        },
        "events: type: azure-native:eventhub:Namespace",
        "eventstelemetry: type: azure-native:eventhub:EventHub",
        "eventHubName: telemetry partitionCount: 4",
        "consumerGroupName: real-group",
        Role("eventsenvAzureEventHubsDataOwner", "f526a384-b230-433a-b45c-95f59c4a2dec", "events"),
        "eventsEventHubsEndpoint: ${events.serviceBusEndpoint}");

    [Fact]
    public Task EventHubs_Basic_keeps_events_for_a_day() => GeneratesAsync(
        (b, api) =>
        {
            var events = b.AddPulumiEventHubs("events", b.Rg("events")).WithSku("Basic");
            events.AddHub("telemetry");
            return api.WithReference(events);
        },
        "eventHubName: telemetry messageRetentionInDays: 1");

    [Fact]
    public Task SignalR() => GeneratesAsync((b, api) => api.WithReference(b.AddPulumiSignalR("signalr", b.Rg("signalr")).WithSku("Standard_S1", 2)),
        "signalr: type: azure-native:signalrservice:SignalR",
        "sku: name: Standard_S1 capacity: 2",
        "disableLocalAuth: true features: - flag: ServiceMode value: Default",
        Role("signalrenvSignalRAppServer", "420fcaa2-552c-430f-98ca-3264be4806c7", "signalr"),
        "signalrHostName: ${signalr.hostName}");

    [Fact]
    public Task Kusto() => GeneratesAsync((b, api) => api.WithReference(b.AddPulumiKustoCluster("kusto", b.Rg("kusto")).WithSku("Standard_E2a_v4")
            .AddReadWriteDatabase("telemetry", "real").WithCreationScript(".create table T (A:string)")),
        "kusto: type: azure-native:kusto:Cluster",
        "sku: name: Standard_E2a_v4 tier: Standard capacity: 2",
        "kustotelemetry: type: azure-native:kusto:ReadWriteDatabase",
        "scriptContent: .create table T (A:string)",
        "kustotelemetryenvUser: type: azure-native:kusto:DatabasePrincipalAssignment",
        "principalId: ${envIdentity.principalId} principalType: App role: User",
        "kustoClusterUri: ${kusto.uri}");

    [Fact]
    public Task Search() => GeneratesAsync((b, api) => api.WithReference(b.AddPulumiSearch("search", b.Rg("search")).WithSku("standard")),
        "search: type: azure-native:search:Service",
        "disableLocalAuth: true",
        "sku: name: standard",
        Role("searchenvSearchIndexDataContributor", "8ebe5a00-799e-43f5-93ac-243d3dce84a7", "search"),
        Role("searchenvSearchServiceContributor", "7ca78c08-252a-4471-8644-bb5ff32d4ba0", "search"));

    [Fact]
    public Task AppConfiguration() => GeneratesAsync((b, api) =>
        {
            var config = b.AddPulumiAppConfiguration("config", b.Rg("config"));
            return api.WithRoleAssignments(config, AzureAppConfigurationRole.AppConfigurationDataReader).WithReference(config);
        },
        "config: type: azure-native:appconfiguration:ConfigurationStore",
        "disableLocalAuth: true",
        Role("configenvAppConfigurationDataReader", "516239f1-63e1-4d78-a4de-a74fb236a071", "config"),
        "configAppConfigEndpoint: ${config.endpoint}");

    [Fact]
    public Task AppConfiguration_role_without_a_reference() => GeneratesAsync(
        (b, api) => api.WithRoleAssignments(b.AddPulumiAppConfiguration("config", b.Rg("config")), AzureAppConfigurationRole.AppConfigurationDataReader),
        Role("configenvAppConfigurationDataReader", "516239f1-63e1-4d78-a4de-a74fb236a071", "config"));

    [Fact]
    public Task KeyVault_role_without_a_reference() => GeneratesAsync(
        (b, api) => api.WithRoleAssignments(b.AddPulumiAzureKeyVault("kv", b.Rg("kv")), AzureKeyVaultRole.KeyVaultSecretsUser),
        Role("kvenvKeyVaultSecretsUser", "4633458b-17de-408a-b874-0445c86b69e6", "kv"));

    [Fact]
    public Task EventHubs_role_without_a_reference() => GeneratesAsync(
        (b, api) => api.WithRoleAssignments(b.AddPulumiEventHubs("events", b.Rg("events")), AzureEventHubsRole.AzureEventHubsDataReceiver),
        "eventsenvAzureEventHubsDataReceiver:");

    [Fact]
    public Task ServiceBus_role_without_a_reference() => GeneratesAsync(
        (b, api) => api.WithRoleAssignments(b.AddPulumiServiceBus("bus", b.Rg("bus")), AzureServiceBusRole.AzureServiceBusDataSender),
        "busenvAzureServiceBusDataSender:");

    [Fact]
    public Task Search_role_without_a_reference() => GeneratesAsync(
        (b, api) => api.WithRoleAssignments(b.AddPulumiSearch("search", b.Rg("search")), AzureSearchRole.SearchIndexDataReader),
        "searchenvSearchIndexDataReader:");

    [Fact]
    public Task SignalR_role_without_a_reference() => GeneratesAsync(
        (b, api) => api.WithRoleAssignments(b.AddPulumiSignalR("signalr", b.Rg("signalr")), AzureSignalRRole.SignalRContributor),
        "signalrenvSignalRContributor:");

    [Fact]
    public Task WebPubSub_role_without_a_reference() => GeneratesAsync(
        (b, api) => api.WithRoleAssignments(b.AddPulumiAzureWebPubSub("wps", b.Rg("wps")), AzureWebPubSubRole.WebPubSubServiceReader),
        "wpsenvWebPubSubServiceReader:");

    [Fact]
    public Task OpenAI_role_without_a_reference() => GeneratesAsync(
        (b, api) => api.WithRoleAssignments(b.AddPulumiOpenAI("openai", b.Rg("openai")), AzureOpenAIRole.CognitiveServicesOpenAIContributor),
        "openaienvCognitiveServicesOpenAIContributor:");

    [Fact]
    public Task Foundry_role_without_a_reference() => GeneratesAsync(
        (b, api) => api.WithRoleAssignments(b.AddPulumiFoundry("foundry", b.Rg("foundry")), FoundryRole.CognitiveServicesUser),
        "foundryenvCognitiveServicesUser:");

    [Fact]
    public Task Messaging_services_existing() => GeneratesAsync((b, api) =>
        {
            var events = b.AddPulumiEventHubs("events", b.Rg("events")).AsExisting("shared-events", "shared-rg");
            events.AddHub("orders");
            var signalr = b.AddPulumiSignalR("signalr", b.Rg("signalr")).AsExisting("shared-signalr", "shared-rg");
            var wps = b.AddPulumiAzureWebPubSub("wps", b.Rg("wps")).AsExisting("shared-wps", "shared-rg");
            wps.AddHub("chat");
            return api.WithReference(events).WithReference(signalr).WithReference(wps);
        },
        "function: azure-native:eventhub:getNamespace arguments: resourceGroupName: shared-rg namespaceName: shared-events",
        "function: azure-native:signalrservice:getSignalR arguments: resourceGroupName: shared-rg resourceName: shared-signalr",
        "function: azure-native:webpubsub:getWebPubSub arguments: resourceGroupName: shared-rg resourceName: shared-wps",
        "eventsorders: type: azure-native:eventhub:EventHub",
        "wpschat: type: azure-native:webpubsub:WebPubSubHub",
        "signalrHostName: ${signalr.hostName}",
        "eventsenvAzureEventHubsDataOwner:",
        "signalrenvSignalRAppServer:",
        "wpsenvWebPubSubServiceOwner:");

    [Fact]
    public async Task The_group_given_to_AsExisting_wins_over_WithResourceGroup()
    {
        var yaml = await GeneratesAsync((b, api) => api.WithReference(
                b.AddPulumiSignalR("signalr", b.AddPulumiAzureResourceGroup("own")).AsExisting("shared-signalr", "shared-rg")),
            "resourceGroupName: shared-rg resourceName: shared-signalr");
        Assert.NotEmpty(yaml);
    }

    public static TheoryData<string, string> ExistingWithoutResourceGroup => new()
    {
        { "sql", "SQL server" }, { "redis", "Redis cache" }, { "managedredis", "Redis cache" }, { "config", "App Configuration store" },
        { "events", "Event Hubs namespace" }, { "signalr", "SignalR service" }, { "wps", "Web PubSub service" },
        { "foundry", "Foundry account" }, { "kv", "key vault" }, { "gateway", "connector gateway" }, { "sandboxes", "sandbox group" },
    };

    private static void AddExisting(IDistributedApplicationBuilder b, string kind, bool configureGroup)
    {
        var shared = configureGroup ? b.AddPulumiAzureResourceGroup("group").AsExisting("shared-rg") : null;
        IResourceBuilder<PulumiAzureResourceGroupResource> Group(string name) => shared ?? b.Rg(name);
        void Use<T>(IResourceBuilder<T> r, Action<IResourceBuilder<T>> existing) where T : PulumiAzureResource
        {
            existing(r);
        }
        switch (kind)
        {
            case "sql": Use(b.AddPulumiAzureSqlServer("sql", Group("sql")), r => r.PublishAsExisting("shared", null)); break;
            case "redis": Use(b.AddPulumiAzureRedis("redis", Group("redis")), r => r.PublishAsExisting("shared", null)); break;
            case "managedredis": Use(b.AddPulumiAzureManagedRedis("redis", Group("redis")), r => r.PublishAsExisting("shared", null)); break;
            case "events": Use(b.AddPulumiEventHubs("events", Group("events")), r => r.PublishAsExisting("shared", null)); break;
            case "signalr": Use(b.AddPulumiSignalR("signalr", Group("signalr")), r => r.PublishAsExisting("shared", null)); break;
            case "wps": Use(b.AddPulumiAzureWebPubSub("wps", Group("wps")), r => r.PublishAsExisting("shared", null)); break;
            case "config": Use(b.AddPulumiAppConfiguration("config", Group("config")), r => r.PublishAsExisting("shared", null)); break;
            case "foundry": Use(b.AddPulumiFoundry("foundry", Group("foundry")), r => r.PublishAsExisting("shared", null)); break;
            case "kv": Use(b.AddPulumiAzureKeyVault("kv", Group("kv")), r => r.PublishAsExisting("shared", null)); break;
            case "gateway": Use(b.AddPulumiAzureConnectorNamespace("gateway", Group("gateway")), r => r.PublishAsExisting("shared", null)); break;
            default: Use(b.AddPulumiAzureSandboxGroup("sandboxes", Group("sandboxes")), r => r.WithAcrPullIdentity(b.AddPulumiAzureUserAssignedIdentity("pull", Group("pull")).PublishAsExisting("pull", "pull-rg")).PublishAsExisting("shared", null)); break;
        }
    }

    [Theory]
    [MemberData(nameof(ExistingWithoutResourceGroup))]
    public async Task Existing_with_a_null_resource_group_uses_the_configured_one(string kind, string _)
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            AddExisting(b, kind, configureGroup: true);
        });
        Assert.Contains("shared-rg", yaml);
        Assert.DoesNotContain("azure-native:resources:ResourceGroup", yaml);
    }

    [Theory]
    [MemberData(nameof(ExistingWithoutResourceGroup))]
    public async Task Existing_without_any_resource_group_fails(string kind, string what)
    {
        var (_, error) = await PublishRunner.PublishAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            AddExisting(b, kind, configureGroup: false);
        });
        Assert.Contains($"is an existing {what} but no resource group is known", error?.ToString());
    }

    [Fact]
    public async Task AppConfiguration_existing()
    {
        var yaml = await GeneratesAsync((b, api) => api.WithReference(b.AddPulumiAppConfiguration("config", b.Rg("config")).PublishAsExisting("shared", "shared-rg")),
            "function: azure-native:appconfiguration:getConfigurationStore arguments: resourceGroupName: shared-rg configStoreName: shared",
            Role("configenvAppConfigurationDataOwner", "5ae67dd6-50cb-40e7-96ff-dc2bfa4b606b", "configExisting"),
            "configAppConfigEndpoint: ${configExisting.endpoint}");
        Assert.DoesNotContain("azure-native:appconfiguration:ConfigurationStore", yaml);
    }

    [Fact]
    public Task OpenAI() => GeneratesAsync((b, api) =>
            api.WithReference(b.AddPulumiOpenAI("openai", b.Rg("openai")).AddDeployment("chat", "gpt-4o", "2024-08-06").WithProperties(d => d.SkuCapacity = 3)),
        "openai: type: azure-native:cognitiveservices:Account",
        "kind: OpenAI",
        "openaichat: type: azure-native:cognitiveservices:Deployment",
        "model: format: OpenAI name: gpt-4o version: 2024-08-06",
        "capacity: 3",
        "name: CHAT_MODELNAME value: chat",
        Role("openaienvCognitiveServicesOpenAIUser", "5e0bd9bd-7b93-4f28-af87-19fc36ad61bd", "openai"),
        "openaiEndpoint: ${openai.properties.endpoint}");

    [Fact]
    public Task ApplicationInsights_and_its_workspace() => GeneratesAsync((b, api) =>
            api.WithReference(b.AddPulumiApplicationInsights("insights", b.Rg("insights")).WithLogAnalyticsWorkspace(b.AddPulumiLogAnalyticsWorkspace("logs", b.Rg("logs")))),
        "logs: type: azure-native:operationalinsights:Workspace",
        "insights: type: azure-native:applicationinsights:Component",
        "workspaceResourceId: ${logs.id}",
        "insightsAppInsightsConnectionString: ${insights.connectionString}",
        "logsLogAnalyticsWorkspaceId: ${logs.id}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AKS_Container_Insights_uses_managed_identity_and_a_data_collection_rule(bool existing)
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            var aks = b.AddPulumiKubernetes("aks", b.Rg("aks"))
                .WithContainerInsights(b.AddPulumiLogAnalyticsWorkspace("logs", b.Rg("logs")));
            if (existing) aks.AsExisting("shared-aks", "platform-rg");
        });
        var flat = string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        if (existing)
        {
            // An existing cluster is never reconfigured, so there is nothing to collect with either.
            Assert.DoesNotContain("azure-native:monitor:", flat);
            return;
        }
        Assert.Contains("omsagent: enabled: true config: logAnalyticsWorkspaceResourceID: ${logs.id} useAADAuth: true", flat);
        Assert.Contains("useAADAuth: \"true\"", yaml); // the add-on reads strings, not booleans
        Assert.Contains("aksContainerInsightsRule: type: azure-native:monitor:DataCollectionRule properties: dataCollectionRuleName: MSCI-", flat);
        Assert.Contains("location: ${logs.location} kind: Linux", flat);
        Assert.Contains("extensionName: ContainerInsights streams: - Microsoft-ContainerInsights-Group-Default " +
            "extensionSettings: dataCollectionSettings: enableContainerLogV2: true", flat);
        Assert.Contains("workspaceResourceId: ${logs.id}", flat);
        Assert.Contains("aksContainerInsightsRuleAssociation: type: azure-native:monitor:DataCollectionRuleAssociation properties: " +
            "associationName: ContainerInsightsExtension resourceUri: ${aks.id} dataCollectionRuleId: ${aksContainerInsightsRule.id}", flat);
    }

    [Fact]
    public Task CosmosDB() => GeneratesAsync((b, api) =>
        {
            var cosmos = b.AddPulumiCosmosDB("cosmos", b.Rg("cosmos"));
            cosmos.AddCosmosDatabase("db", "real-db").AddContainer("items", ["/tenant", "/id"]);
            return api.WithReference(cosmos);
        },
        "cosmos: type: azure-native:cosmosdb:DatabaseAccount",
        "disableLocalAuth: true",
        "capabilities: - name: EnableServerless",
        "databaseName: real-db location: ${location} resource: id: real-db",
        "partitionKey: paths: - /tenant - /id kind: MultiHash version: 2",
        "cosmosenvRoleAssignment: type: azure-native:cosmosdb:SqlResourceSqlRoleAssignment",
        "roleDefinitionId: ${cosmos.id}/sqlRoleDefinitions/00000000-0000-0000-0000-000000000002 scope: ${cosmos.id}",
        "cosmosConnectionString: ${cosmos.documentEndpoint}");

    [Fact]
    public async Task CosmosDB_with_access_keys()
    {
        var yaml = await GeneratesAsync((b, api) =>
            {
                var cosmos = b.AddPulumiCosmosDB("cosmos", b.Rg("cosmos")).WithAccessKeyAuthentication();
                cosmos.AddCosmosDatabase("db");
                return api.WithReference(cosmos);
            },
            "disableLocalAuth: false",
            "secretName: connectionstrings--cosmos properties: value: fn::secret: AccountEndpoint=${cosmos.documentEndpoint};AccountKey=${cosmosKeys.primaryMasterKey}",
            "secretName: connectionstrings--db properties: value: fn::secret: AccountEndpoint=${cosmos.documentEndpoint};AccountKey=${cosmosKeys.primaryMasterKey};Database=db",
            Role("cosmosKvenvSecretsUser", "4633458b-17de-408a-b874-0445c86b69e6", "cosmosKv"));
        Assert.DoesNotContain("SqlRoleAssignment", yaml);
    }

    [Fact]
    public Task PostgreSQL() => GeneratesAsync((b, api) => api.WithReference(b.AddPulumiPostgreSQL("pg", b.Rg("pg")).AddDatabase("db", "real-db")),
        "pg: type: azure-native:dbforpostgresql:Server",
        "authConfig: activeDirectoryAuth: Enabled passwordAuth: Disabled",
        "databaseName: real-db",
        "pgenvAdministrator: type: azure-native:dbforpostgresql:Administrator",
        "objectId: ${envIdentity.principalId} principalName: ${envIdentity.name} principalType: ServicePrincipal",
        // Azure takes one change to a server at a time.
        "dependsOn: - ${pgFirewallRuleAllowAllAzureIps}",
        // The database waits for the administrator, so destroy drops the database before the administrator.
        "dependsOn: - ${pgenvAdministrator}",
        "pgHostName: ${pg.fullyQualifiedDomainName}");

    [Fact]
    public async Task PostgreSQL_with_a_password()
    {
        var yaml = await GeneratesAsync((b, api) => api.WithReference(b.AddPulumiPostgreSQL("pg", b.Rg("pg")).WithPasswordAuthentication().AddDatabase("db")),
            "authConfig: activeDirectoryAuth: Disabled passwordAuth: Enabled",
            "administratorLogin: ${pgAdministratorLogin} administratorLoginPassword: ${pgAdministratorPassword}",
            "pgAdministratorPassword: type: string secret: true",
            "fn::secret: Host=${pg.fullyQualifiedDomainName};Username=${pgAdministratorLogin};Password=${pgAdministratorPassword};Database=db",
            Role("pgKvenvSecretsUser", "4633458b-17de-408a-b874-0445c86b69e6", "pgKv"));
        Assert.DoesNotContain("dbforpostgresql:Administrator ", yaml);
    }

    [Fact]
    public Task Redis() => GeneratesAsync((b, api) => api.WithReference(b.AddPulumiAzureRedis("cache", b.Rg("cache"))),
        "cache: type: azure-native:redis:Redis",
        "disableAccessKeyAuthentication: true redisConfiguration: aadEnabled: true",
        "cacheenvContributor: type: azure-native:redis:AccessPolicyAssignment",
        "accessPolicyName: Data Contributor objectId: ${envIdentity.principalId}",
        "cacheConnectionString: ${cache.hostName},ssl=true");

    [Fact]
    public async Task Redis_with_access_keys()
    {
        var yaml = await GeneratesAsync((b, api) => api.WithReference(b.AddPulumiAzureRedis("cache", b.Rg("cache")).WithAccessKeyAuthentication()),
            "function: azure-native:redis:listRedisKeys",
            "fn::secret: ${cache.hostName},ssl=true,password=${cacheKeys.primaryKey}",
            Role("cacheenvKvSecretsUser", "4633458b-17de-408a-b874-0445c86b69e6", "cacheKv"));
        Assert.DoesNotContain("AccessPolicyAssignment", yaml);
    }

    [Fact]
    public Task Managed_Redis() => GeneratesAsync((b, api) => api.WithReference(b.AddPulumiAzureManagedRedis("cache", b.Rg("cache"))),
        "cache: type: azure-native:redisenterprise:RedisEnterprise",
        "accessKeysAuthentication: Disabled port: 10000",
        "accessPolicyName: default user: objectId: ${envIdentity.principalId}",
        "cacheConnectionString: ${cache.hostName}:10000,ssl=true");

    [Fact]
    public Task Managed_Redis_with_access_keys() => GeneratesAsync(
        (b, api) => api.WithReference(b.AddPulumiAzureManagedRedis("cache", b.Rg("cache")).WithAccessKeyAuthentication()),
        "accessKeysAuthentication: Enabled",
        "function: azure-native:redisenterprise:listDatabaseKeys",
        "fn::secret: ${cache.hostName}:10000,ssl=true,password=${cacheKeys.primaryKey}");

    [Theory]
    [InlineData("GP_Gen5_2", "GeneralPurpose")]
    [InlineData("BC_Gen5_4", "BusinessCritical")]
    [InlineData("HS_Gen5_4", "Hyperscale")]
    [InlineData("StandardPool", "Standard")]
    [InlineData("PremiumPool", "Premium")]
    [InlineData("BasicPool", "Basic")]
    public Task Sql_pooled_database_has_the_pools_tier(string poolSku, string tier) => GeneratesAsync((b, api) =>
        {
            var sql = b.AddPulumiAzureSqlServer("sql", b.Rg("sql"));
            return api.WithReference(sql.AddDatabase("db").WithElasticPool(sql.AddElasticPool("pool", sku: poolSku)));
        }, $"elasticPoolId: ${{sqlpool.id}} sku: name: ElasticPool tier: {tier}");

    [Fact]
    public Task Sql() => GeneratesAsync((b, api) =>
        {
            var sql = b.AddPulumiAzureSqlServer("sql", b.Rg("sql"));
            return api.WithReference(sql.AddDatabase("db", "real-db").WithElasticPool(sql.AddElasticPool("pool")));
        },
        "sql: type: azure-native:sql:Server",
        "administrators: administratorType: ActiveDirectory login: ${sqlAdminIdentity.name} sid: ${sqlAdminIdentity.principalId}",
        "azureADOnlyAuthentication: true",
        "databaseName: real-db location: ${location} elasticPoolId: ${sqlpool.id}",
        "sqldbenvRoles: type: azure-native:resources:AzurePowerShellScript",
        "sqlSqlServerFqdn: ${sql.fullyQualifiedDomainName}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sql_database_is_free_tier_unless_it_takes_the_default_azure_sku(bool azureDefault)
    {
        var yaml = await GeneratesAsync((b, api) =>
            {
                var database = b.AddPulumiAzureSqlServer("sql", b.Rg("sql")).AddDatabase("db");
                if (azureDefault) database.WithDefaultAzureSku();
                return api.WithReference(database);
            },
            "sqldb: type: azure-native:sql:Database");
        Assert.Equal(!azureDefault, yaml.Contains("useFreeLimit: true"));
        Assert.Equal(!azureDefault, yaml.Contains("freeLimitExhaustionBehavior: AutoPause"));
        Assert.Equal(!azureDefault, yaml.Contains("GP_S_Gen5_2"));
    }

    [Fact]
    public async Task Sql_existing()
    {
        var yaml = await GeneratesAsync((b, api) => api.WithReference(b.AddPulumiAzureSqlServer("sql", b.Rg("sql")).PublishAsExisting("shared", "shared-rg").AddDatabase("db")),
            "function: azure-native:sql:getServer",
            "sqldb: type: azure-native:sql:Database",
            "sqlSqlServerFqdn: ${sqlExisting.fullyQualifiedDomainName}");
        Assert.DoesNotContain("azure-native:sql:Server ", yaml);
    }

    [Fact]
    public Task KeyVault() => GeneratesAsync((b, api) =>
            api.WithReference(b.AddPulumiAzureKeyVault("vault", b.Rg("vault")).AddSecret("token", b.AddParameter("api-token", "s3cr3t", secret: true))),
        "vault: type: azure-native:keyvault:Vault",
        "enableRbacAuthorization: true",
        "aspireSecretvaultSecrettokenValue: type: string secret: true",
        "secretName: token properties: value: fn::secret: ${aspireSecretvaultSecrettokenValue}",
        Role("vaultenvKeyVaultAdministrator", "00482a5a-887f-4fb3-b363-3b7fe8e74483", "vault"),
        "vaultVaultUri: ${vault.properties.vaultUri}");

    [Fact]
    public async Task KeyVault_existing()
    {
        var yaml = await GeneratesAsync((b, api) => api.WithReference(b.AddPulumiAzureKeyVault("vault", b.Rg("vault")).PublishAsExisting("shared", "shared-rg")),
            "function: azure-native:keyvault:getVault arguments: resourceGroupName: shared-rg vaultName: shared",
            Role("vaultenvKeyVaultAdministrator", "00482a5a-887f-4fb3-b363-3b7fe8e74483", "vaultExisting"));
        Assert.DoesNotContain("azure-native:keyvault:Vault", yaml);
    }

    [Fact]
    public Task Container_registry() => GeneratesAsync((b, _) => b.AddPulumiAzureContainerRegistry("registry", b.Rg("registry")).WithPurgeTask("0 1 * * *", filter: "api:.*"),
        "registry: type: azure-native:containerregistry:Registry",
        "registryPurgeOldImages0: type: azure-native:containerregistry:Task",
        "schedule: 0 1 * * *",
        "registryLoginServer: ${registry.loginServer}");

    [Fact]
    public async Task Registry_roles_of_an_app_go_to_its_identity_without_repeating_the_environments_AcrPull()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            var registry = b.AddPulumiAzureContainerRegistry("registry", b.Rg("registry"));
            b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env")).WithAzureContainerRegistry(registry);
            foreach (var app in new[] { "api", "web" })
                b.AddContainer(app, "nginx").WithRoleAssignments(registry, AzureContainerRegistryRole.AcrPull, AzureContainerRegistryRole.AcrPush);
        });

        Assert.Contains("registryenvAcrPush", yaml);
        Assert.Single(yaml.Split("roleDefinitions/8311e382-0749-4cb8-b61a-304f252e45ec")[1..]);
        Assert.Single(yaml.Split("roleDefinitions/7f951dda-4ed3-4680-a7ca-43fe172d538d")[1..]);
    }

    [Fact]
    public async Task Registry_roles_of_a_pull_identity_and_the_apps_that_run_as_it_are_assigned_once()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            var registry = b.AddPulumiAzureContainerRegistry("registry", b.Rg("registry"));
            var pull = b.AddPulumiAzureUserAssignedIdentity("pull", b.Rg("pull"));
            b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env")).WithAzureContainerRegistry(registry).WithAcrPullIdentity(pull);
            pull.WithRoleAssignments(registry, AzureContainerRegistryRole.AcrPull, AzureContainerRegistryRole.AcrPush);
            b.AddContainer("api", "nginx").WithRoleAssignments(registry, AzureContainerRegistryRole.AcrPush);
        });

        Assert.Single(yaml.Split("roleDefinitions/8311e382-0749-4cb8-b61a-304f252e45ec")[1..]);
        Assert.Single(yaml.Split("roleDefinitions/7f951dda-4ed3-4680-a7ca-43fe172d538d")[1..]);
    }

    [Fact]
    public Task An_existing_SQL_server_gets_a_firewall_rule_of_the_stacks_own() => GeneratesAsync(
        (b, api) => api.WithReference(b.AddPulumiAzureSqlServer("sql", b.Rg("sql")).PublishAsExisting("shared", "shared-rg").AddDatabase("db")),
        "sqlFirewallRuleAllowAllAzureIps: type: azure-native:sql:FirewallRule",
        "firewallRuleName: AllowAllAzureIps-${pulumi.project}-${pulumi.stack}");

    [Fact]
    public Task Storage() => GeneratesAsync((b, api) => api.WithReference(b.AddPulumiStorage("storage", b.Rg("storage")).AddBlobs("blobs")),
        "storage: type: azure-native:storage:StorageAccount",
        "allowSharedKeyAccess: false",
        Role("storageenvBlobRoleAssignment", "ba92f5b4-2d11-453d-a403-e96b0029c9fe", "storage"),
        "storageBlobEndpoint: ${storage.primaryEndpoints.blob}");

    [Fact]
    public Task Storage_children_a_perimeter_rule_and_a_private_endpoint() => GeneratesAsync((b, api) =>
        {
            var storage = b.AddPulumiStorage("storage", b.Rg("storage"));
            storage.AddBlobContainer("images", "real-images");
            storage.AddQueue("jobs", "real-jobs");
            storage.AddTables("tables");
            b.AddPulumiVirtualNetwork("vnet", b.Rg("vnet")).AddSubnet("endpoints", "10.0.1.0/24").AddPrivateEndpoint(b.AddPulumiFoundry("foundry", b.Rg("foundry")));
            var rule = new AzureNspAccessRule { Name = "office", Direction = NetworkSecurityPerimeterAccessRuleDirection.Inbound };
            rule.AddressPrefixes.Add("203.0.113.0/24");
            b.AddPulumiNetworkSecurityPerimeter("nsp", b.Rg("nsp")).WithAccessRule(rule);
            return null;
        },
        "type: azure-native:storage:BlobContainer",
        "containerName: real-images",
        "type: azure-native:storage:Queue ",
        "queueName: real-jobs",
        "type: azure-native:network:PrivateEndpoint ",
        "groupIds: - account",
        "type: azure-native:network:PrivateDnsZoneGroup",
        "type: azure-native:network:NspAccessRule",
        "addressPrefixes: - 203.0.113.0/24");

    [Fact]
    public Task API_Management_children() => GeneratesAsync((b, api) =>
        {
            var apim = b.AddPulumiAzureApiManagement("apim", b.Rg("apim"), new() { PublisherEmail = "apis@example.com", PublisherName = "Example" }).WithPolicy("<policies><inbound /></policies>");
            apim.AddBackend("orders", "https://orders.example");
            apim.AddProduct("starter", "Starter").WithApi(apim.AddApi("people", "people"));
            return null;
        },
        "type: azure-native:apimanagement:Backend",
        "url: https://orders.example",
        "type: azure-native:resources:Deployment",
        "type: azure-native:apimanagement:Product ",
        "deletedWith: ${apim}",
        "type: azure-native:apimanagement:ProductApi");

    [Fact]
    public Task Foundry_capability_host_and_Bing_connection() => GeneratesAsync((b, api) =>
        {
            var project = b.AddPulumiFoundry("foundry", b.Rg("foundry")).AddProject("project");
            project.AddCapabilityHost("host").WithCosmosDB(b.AddPulumiCosmosDB("cosmos", b.Rg("cosmos"))).WithStorage(b.AddPulumiStorage("storage", b.Rg("storage"))).WithSearch(b.AddPulumiSearch("search", b.Rg("search")));
            project.AddBingGroundingConnection("bing", "/subscriptions/s/resourceGroups/r/providers/Microsoft.Bing/accounts/b", b.AddParameter("bing-key", "k", secret: true));
            return null;
        },
        "type: azure-native:cognitiveservices/v20251201:ProjectCapabilityHost",
        "type: azure-native:cognitiveservices:ProjectConnection",
        "category: GroundingWithBingSearch");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Bing_connection_is_on_the_project_and_holds_the_parameter_value_or_else_the_config_entry(bool hasValue)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            // An empty value counts as none.
            builder.Configuration["Parameters:bing-key"] = hasValue ? "s3cret-value" : "";
            builder.AddPulumiStack("my-app", "dev");
            builder.AddPulumiFoundry("foundry", builder.Rg("foundry")).AddProject("project")
                .AddBingGroundingConnection("bing", "/subscriptions/s/resourceGroups/r/providers/Microsoft.Bing/accounts/b", builder.AddParameter("bing-key", secret: true));
        });

        var flat = string.Join(' ', yaml.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Replace("\"", "");
        Assert.DoesNotContain("s3cret-value", flat);
        Assert.DoesNotContain("AccountConnection", flat);
        Assert.Contains("foundryprojectbing: type: azure-native:cognitiveservices:ProjectConnection", flat);
        Assert.Contains($"key: ${{{(hasValue ? "aspireSecretbingKeyValue" : "bingKey")}}}", flat);
        Assert.Equal(!hasValue, flat.Contains("bingKey: type: string secret: true"));
    }

    [Fact]
    public Task Container_Apps_job() => GeneratesAsync((b, _) => b.AddContainer("job", "nginx").PublishAsScheduledPulumiContainerAppJob("0 1 * * *"),
        "type: azure-native:app:Job",
        "cronExpression: 0 1 * * *");

    [Fact]
    public Task Container_Apps_event_triggered_job() => GeneratesAsync((b, _) => b.AddContainer("job", "nginx")
            .PublishAsEventTriggeredPulumiContainerAppJob(scale =>
            {
                scale.MaxExecutions = 5;
                scale.PollingInterval = 10;
                scale.AddRule("queue", "azure-servicebus", new Dictionary<string, string> { ["queueName"] = "jobs" }, useEnvironmentIdentity: true);
            }),
        "type: azure-native:app:Job",
        "triggerType: Event",
        "eventTriggerConfig:",
        "maxExecutions: 5",
        "pollingInterval: 10",
        "type: azure-servicebus",
        "identity: ${");

    [Fact]
    public async Task Container_Apps_event_triggered_job_needs_a_rule()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            b.AddPulumiAzureContainerAppEnvironment("aca", b.Rg("aca"));
            b.AddContainer("job", "nginx").PublishAsEventTriggeredPulumiContainerAppJob(_ => { });
        }));
        Assert.Contains("needs at least one scale rule", error.ToString());
    }

    public static TheoryData<string> ExistingResources => ["apim", "events", "signalr", "wps", "aca", "foundry", "acr", "redis", "managed-redis", "sql", "storage"];

    [Theory]
    [MemberData(nameof(ExistingResources))]
    public async Task An_existing_resource_is_looked_up_and_not_created(string kind)
    {
        var (function, created) = kind switch
        {
            "apim" => ("apimanagement:getApiManagementService", "apimanagement:ApiManagementService"),
            "events" => ("eventhub:getNamespace", "eventhub:Namespace"),
            "signalr" => ("signalrservice:getSignalR", "signalrservice:SignalR"),
            "wps" => ("webpubsub:getWebPubSub", "webpubsub:WebPubSub"),
            "aca" => ("app:getManagedEnvironment", "app:ManagedEnvironment"),
            "foundry" => ("cognitiveservices:getAccount", "cognitiveservices:Account"),
            "acr" => ("containerregistry:getRegistry", "containerregistry:Registry"),
            "redis" => ("redis:getRedis", "redis:Redis"),
            "managed-redis" => ("redisenterprise:getRedisEnterprise", "redisenterprise:RedisEnterprise"),
            "sql" => ("sql:getServer", "sql:Server"),
            _ => ("storage:getStorageAccount", "storage:StorageAccount"),
        };
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            _ = kind switch
            {
                "apim" => (object)b.AddPulumiAzureApiManagement("r", b.Rg("r")).PublishAsExisting("shared", "shared-rg"),
                "events" => b.AddPulumiEventHubs("r", b.Rg("r")).PublishAsExisting("shared", "shared-rg"),
                "signalr" => b.AddPulumiSignalR("r", b.Rg("r")).PublishAsExisting("shared", "shared-rg"),
                "wps" => b.AddPulumiAzureWebPubSub("r", b.Rg("r")).PublishAsExisting("shared", "shared-rg"),
                "aca" => b.AddPulumiAzureContainerAppEnvironment("r", b.Rg("r")).PublishAsExisting("shared", "shared-rg")
                    .WithAzureContainerRegistry(b.AddPulumiAzureContainerRegistry("registry", b.Rg("registry"))),
                "foundry" => b.AddPulumiFoundry("r", b.Rg("r")).PublishAsExisting("shared", "shared-rg"),
                "acr" => b.AddPulumiAzureContainerRegistry("r", b.Rg("r")).PublishAsExisting("shared", "shared-rg"),
                "redis" => b.AddPulumiAzureRedis("r", b.Rg("r")).PublishAsExisting("shared", "shared-rg"),
                "managed-redis" => b.AddPulumiAzureManagedRedis("r", b.Rg("r")).PublishAsExisting("shared", "shared-rg"),
                "sql" => b.AddPulumiAzureSqlServer("r", b.Rg("r")).PublishAsExisting("shared", "shared-rg"),
                _ => b.AddPulumiStorage("r", b.Rg("r")).PublishAsExisting("shared", "shared-rg"),
            };
        });

        Assert.Contains($"function: \"azure-native:{function}\"", yaml);
        Assert.DoesNotContain($"type: \"azure-native:{created}\"", yaml);
    }

    [Fact]
    public void Connection_strings_of_deployed_resources()
    {
        var b = DistributedApplication.CreateBuilder(["--operation", "publish", "--step", "publish"]);
        b.AddPulumiStack("my-app", "dev");
        var expressions = new Dictionary<string, IResourceBuilder<IResourceWithConnectionString>>
        {
            ["{busServiceBusEndpoint}"] = b.AddPulumiServiceBus("bus", b.Rg("bus")),
            ["Endpoint={bus2ServiceBusEndpoint};EntityPath=real"] = b.AddPulumiServiceBus("bus2", b.Rg("bus2")).AddServiceBusQueue("q", "real"),
            ["{eventsEventHubsEndpoint}"] = b.AddPulumiEventHubs("events", b.Rg("events")),
            ["Endpoint=https://{signalrHostName};AuthType=azure"] = b.AddPulumiSignalR("signalr", b.Rg("signalr")),
            ["Data Source={kustoClusterUri};Initial Catalog=real"] = b.AddPulumiKustoCluster("kusto", b.Rg("kusto")).AddReadWriteDatabase("kdb", "real"),
            ["Endpoint={searchEndpoint}"] = b.AddPulumiSearch("search", b.Rg("search")),
            ["{configAppConfigEndpoint}"] = b.AddPulumiAppConfiguration("config", b.Rg("config")),
            ["Endpoint={openaiEndpoint};Deployment=chat"] = b.AddPulumiOpenAI("openai", b.Rg("openai")).AddDeployment("chat", "gpt-4o", "2024-08-06"),
            ["{insightsAppInsightsConnectionString}"] = b.AddPulumiApplicationInsights("insights", b.Rg("insights")),
            ["AccountEndpoint={cosmosConnectionString};Database=real;"] = b.AddPulumiCosmosDB("cosmos", b.Rg("cosmos")).AddCosmosDatabase("cdb", "real"),
            ["Host={pgHostName};Database=real"] = b.AddPulumiPostgreSQL("pg", b.Rg("pg")).AddDatabase("pdb", "real"),
            ["{cacheConnectionString}"] = b.AddPulumiAzureRedis("cache", b.Rg("cache")),
            ["{cache2ConnectionString}"] = b.AddPulumiAzureManagedRedis("cache2", b.Rg("cache2")),
            ["{vaultVaultUri}"] = b.AddPulumiAzureKeyVault("vault", b.Rg("vault")),
            ["{storageBlobEndpoint}"] = b.AddPulumiStorage("storage", b.Rg("storage")).AddBlobs("blobs"),
        };
        Assert.Equal(string.Join('\n', expressions.Keys), string.Join('\n', expressions.Values.Select(r =>
            // "{my-app.outputs.<name>}", with the name of the resource before it is bound to the stack.
            System.Text.RegularExpressions.Regex.Replace(r.Resource.ConnectionStringExpression.ValueExpression, @"\{[\w-]+\.outputs\.", "{"))));
    }
}
