using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.EventHubs;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.ServiceBus;
using Sheridan.Aspire.Pulumi.Azure.SignalR;
using Sheridan.Aspire.Pulumi.Azure.WebPubSub;

// The options of Service Bus, Event Hubs, SignalR and Web PubSub (#466 to #469), only for Azure. E2E__Variant picks one,
// each on a stack of its own:
//   options   roles, SKU, consumer group, SignalR in default mode, Web PubSub event handlers on Container Apps and App Service
//   private   the four behind private endpoints (Service Bus becomes Premium, so destroy it soon)
//   existing  Event Hubs, SignalR and Web PubSub of "options" with AsExisting, named by E2E__Existing__*
//   sku       Event Hubs on a SKU that is not the default (Basic)
var builder = DistributedApplication.CreateBuilder(args);

var variant = builder.Configuration["E2E:Variant"] ?? "options";
if (variant is not ("options" or "private" or "existing" or "sku"))
{
    throw new InvalidOperationException($"E2E__Variant is '{variant}'. Use options, private, existing or sku.");
}

var stack = builder.AddPulumiStack($"e2e-msg{variant}", "dev");

// Some Azure names are shared by everyone. Set E2E__UniqueName to something of your own to deploy.
if (builder.Configuration["E2E:UniqueName"] is { Length: > 0 } uniqueName)
{
    stack.WithUniqueNames(uniqueName);
}

// East US unless set. Some subscriptions can't create every resource there.
if (builder.Configuration["E2E:Location"] is { Length: > 0 } location)
{
    stack.WithConfig("location", location);
}

// One group for the whole app, so that there is one thing to look at and to delete.
var group = builder.AddPulumiAzureResourceGroup("shared");

// The names carry the variant, so that local images don't collide with those of another AppHost.
var environment = builder.AddPulumiAzureContainerAppEnvironment($"env-{variant}", group);

var api = builder.AddDotnetProject($"api-{variant}", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment);

switch (variant)
{
    case "options":
        Options();
        break;
    case "private":
        Private();
        break;
    case "existing":
        Existing();
        break;
    default:
        api.WithReference(builder.AddPulumiEventHubs("eventhubs", group).WithSku("Basic").AddHub("telemetry"))
            .WithEnvironment("E2E__Checks", "telemetry");
        break;
}

builder.Build().Run();

void Options()
{
    var bus = builder.AddPulumiServiceBus("messaging", group);
    bus.AddServiceBusQueue("orders");
    bus.AddServiceBusTopic("events")
        .AddServiceBusSubscription("audit")
        .WithProperties(subscription => subscription.Rules.Add(new("keep") { CorrelationFilter = { Subject = "keep" } }));

    var hubs = builder.AddPulumiEventHubs("eventhubs", group).WithSku("Standard");
    var telemetry = hubs.AddHub("telemetry");
    var processor = telemetry.AddConsumerGroup("processor");

    var signalR = builder.AddPulumiSignalR("chat", group).WithSku("Standard_S1");

    var webPubSub = builder.AddPulumiWebPubSub("webhooks", group);

    api.WithReference(bus)
        .WithRoleAssignments(bus, AzureServiceBusRole.AzureServiceBusDataSender, AzureServiceBusRole.AzureServiceBusDataReceiver)
        .WithReference(telemetry)
        .WithReference(processor)
        .WithRoleAssignments(hubs, AzureEventHubsRole.AzureEventHubsDataSender, AzureEventHubsRole.AzureEventHubsDataReceiver)
        .WithReference(signalR)
        .WithRoleAssignments(signalR, AzureSignalRRole.SignalRAppServer)
        .WithReference(webPubSub)
        .WithRoleAssignments(webPubSub, AzureWebPubSubRole.WebPubSubServiceOwner)
        .WithEnvironment("E2E__Name", "containerapp")
        .WithEnvironment("E2E__Checks", "messaging,telemetry,processor,chat,webhooks");

    // The hubs call the apps back, one on each kind of environment.
    var appService = builder.AddPulumiAzureAppServiceEnvironment("appsvc-options", group);
    var web = builder.AddDotnetProject("web-options", "../../TestApi/TestApi.csproj")
        .WithHttpEndpoint()
        .WithExternalHttpEndpoints()
        .WithHttpHealthCheck("/")
        .WithComputeEnvironment(appService)
        .WithEnvironment("E2E__Name", "appservice");

    webPubSub.AddHub("tocontainerapp")
        .AddEventHandler(ReferenceExpression.Create($"{api.GetEndpoint("http")}/eventhandler/{{event}}"));
    webPubSub.AddHub("toappservice")
        .AddEventHandler(ReferenceExpression.Create($"{web.GetEndpoint("http")}/eventhandler/{{event}}"));
    api.WithEnvironment("E2E__WebhookHubs", "tocontainerapp=containerapp,toappservice=appservice");
}

void Private()
{
    var vnet = builder.AddPulumiVirtualNetwork("vnet", group, "10.0.0.0/16");
    var apps = vnet.AddSubnet("apps", "10.0.0.0/23");
    var endpoints = vnet.AddSubnet("endpoints", "10.0.2.0/24");
    environment.WithDelegatedSubnet(apps);

    var bus = builder.AddPulumiServiceBus("messaging", group);
    bus.AddServiceBusQueue("orders");
    bus.AddServiceBusTopic("events")
        .AddServiceBusSubscription("audit")
        .WithProperties(subscription => subscription.Rules.Add(new("keep") { CorrelationFilter = { Subject = "keep" } }));
    var hubs = builder.AddPulumiEventHubs("eventhubs", group);
    var telemetry = hubs.AddHub("telemetry");
    var signalR = builder.AddPulumiSignalR("signalr", group, AzureSignalRServiceMode.Serverless);
    var webPubSub = builder.AddPulumiWebPubSub("webpubsub", group);

    endpoints.AddPrivateEndpoint(bus);
    endpoints.AddPrivateEndpoint(hubs);
    endpoints.AddPrivateEndpoint(signalR);
    endpoints.AddPrivateEndpoint(webPubSub);

    api.WithReference(bus)
        .WithReference(telemetry)
        .WithReference(signalR)
        .WithReference(webPubSub)
        .WithEnvironment("E2E__Checks", "messaging,telemetry,signalr,webpubsub");
}

void Existing()
{
    var sharedGroup = builder.Configuration["E2E:Existing:Group"] ?? "e2e-msgoptions-shared-dev";
    string Name(string key) => builder.Configuration[$"E2E:Existing:{key}"] is { Length: > 0 } name ? name : $"e2e-unset-{key.ToLowerInvariant()}";

    var hubs = builder.AddPulumiEventHubs("eventhubs", group).AsExisting(Name("EventHubs"), sharedGroup);
    // A hub of this app's own, added to the shared namespace.
    var telemetry = hubs.AddHub("telemetry", "existing");
    var signalR = builder.AddPulumiSignalR("chat", group).AsExisting(Name("SignalR"), sharedGroup);
    var webPubSub = builder.AddPulumiWebPubSub("webpubsub", group).AsExisting(Name("WebPubSub"), sharedGroup);

    api.WithReference(telemetry)
        .WithReference(signalR)
        .WithReference(webPubSub)
        .WithEnvironment("E2E__Checks", "telemetry,chat,webpubsub");
}
