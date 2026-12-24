using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppConfiguration;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.ApplicationInsights;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.PostgreSQL;
using Sheridan.Aspire.Pulumi.Azure.Redis;
using Sheridan.Aspire.Pulumi.Azure.ServiceBus;
using Sheridan.Aspire.Pulumi.Azure.Storage;

// A frontend calling an API that uses storage, databases, messaging and configuration together.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-webapp", "dev");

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

var environment = builder.AddPulumiAzureContainerAppEnvironment("env").WithResourceGroup(group);

var storage = builder.AddPulumiStorage("storage").WithResourceGroup(group).RunAsEmulator();
var blobs = storage.AddBlobs("blobs");
var queues = storage.AddQueues("queues");
var tables = storage.AddTables("tables");

var cosmos = builder.AddPulumiCosmosDB("cosmos").WithResourceGroup(group).RunAsEmulator();
var items = cosmos.AddCosmosDatabase("db").AddContainer("items", "/id");

var postgres = builder.AddPulumiPostgreSQL("postgres").WithResourceGroup(group).RunAsContainer();
var appdb = postgres.AddDatabase("appdb");

var cache = builder.AddPulumiAzureManagedRedis("managed").WithResourceGroup(group).RunAsContainer();

var messaging = builder.AddPulumiServiceBus("messaging").WithResourceGroup(group).RunAsEmulator();
messaging.AddServiceBusQueue("orders");
messaging.AddServiceBusTopic("events")
    .AddServiceBusSubscription("audit")
    .WithProperties(subscription => subscription.Rules.Add(new("keep") { CorrelationFilter = { Subject = "keep" } }));

var appConfig = builder.AddPulumiAppConfiguration("appconfig").WithResourceGroup(group).RunAsEmulator();

var backend = builder.AddDotnetProject("backend", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(blobs)
    .WithReference(queues)
    .WithReference(tables)
    .WithReference(items)
    .WithReference(appdb)
    .WithReference(cache)
    .WithReference(messaging)
    .WithReference(appConfig)
    .WaitFor(storage)
    .WaitFor(items)
    .WaitFor(appdb)
    .WaitFor(cache)
    .WaitFor(messaging)
    .WaitFor(appConfig);
var checks = "blobs,queues,tables,items,appdb,managed,messaging,appconfig";

// No local counterpart, so these are only there when deployed.
if (builder.ExecutionContext.IsPublishMode)
{
    var vault = builder.AddPulumiAzureKeyVault("vault").WithResourceGroup(group);
    var insights = builder.AddPulumiApplicationInsights("insights").WithResourceGroup(group);
    backend.WithReference(vault).WithReference(insights);
    checks += ",vault,insights";
}

backend.WithEnvironment("E2E__Checks", checks);

builder.AddDotnetProject("web", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(backend)
    .WaitFor(backend);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class WebAppAppHost;
