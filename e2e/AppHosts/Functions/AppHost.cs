using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.EventHubs;
using Sheridan.Aspire.Pulumi.Azure.Functions;
using Sheridan.Aspire.Pulumi.Azure.PostgreSQL;
using Sheridan.Aspire.Pulumi.Azure.ServiceBus;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Azure.Storage;

var builder = DistributedApplication.CreateBuilder(args);

// Where the function app is deployed: aca (Container Apps, unless set), appservice or aks. Each has its own stack.
var compute = builder.Configuration["E2E:Compute"] ?? "aca";
// E2E__Suffix (such as "-b") names the stack and the two apps apart from another run's.
var suffix = builder.Configuration["E2E:Suffix"];
var stack = builder.AddPulumiStack((compute == "aca" ? "e2e-functions" : $"e2e-functions-{compute}") + suffix, "dev");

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

IResourceBuilder<IComputeEnvironmentResource> environment = compute switch
{
    "aca" => builder.AddPulumiAzureContainerAppEnvironment("env", group),
    "appservice" => builder.AddPulumiAzureAppServiceEnvironment("appsvc", group),
    "aks" => Cluster(),
    _ => throw new InvalidOperationException($"E2E__Compute is '{compute}'. Use aca, appservice or aks."),
};

// E2E__Private=true (Container Apps only, on a new stack): the apps are in a virtual network and reach both databases
// through private endpoints, with public access off.
IResourceBuilder<PulumiSubnetResource>? endpoints = null;
if (builder.Configuration["E2E:Private"] == "true")
{
    var vnet = builder.AddPulumiVirtualNetwork("vnet", group, "10.0.0.0/16");
    var apps = vnet.AddSubnet("apps", "10.0.0.0/23");
    endpoints = vnet.AddSubnet("endpoints", "10.0.2.0/24");
    if (environment.Resource is not AzureContainerAppEnvironmentResource)
    {
        throw new InvalidOperationException("E2E__Private needs Container Apps.");
    }

    builder.CreateResourceBuilder((AzureContainerAppEnvironmentResource)environment.Resource).WithDelegatedSubnet(apps);
}

var storage = builder.AddPulumiStorage("storage", group).RunAsEmulator();
var blobs = storage.AddBlobs("blobs");
var queues = storage.AddQueues("queues");

var messaging = builder.AddPulumiServiceBus("messaging", group).RunAsEmulator();
messaging.AddServiceBusQueue("orders");
messaging.AddServiceBusTopic("events")
    .AddServiceBusSubscription("audit");

var cosmos = builder.AddPulumiCosmosDB("cosmos", group).RunAsEmulator();
var database = cosmos.AddCosmosDatabase("db");
database.AddContainer("items", "/id");
// The trigger's leases. A managed identity can't create it at run time.
database.AddContainer("leases", "/id");

var postgres = builder.AddPulumiPostgreSQL("postgres", group).RunAsContainer();
// Some subscriptions can't create PostgreSQL where the rest of the app goes.
if (builder.Configuration["E2E:PostgresLocation"] is { Length: > 0 } postgresLocation)
{
    postgres.ConfigureInfrastructure(infra => infra.PostgreSqlFlexibleServer.Set("location", postgresLocation));
}

// E2E__PostgresPassword=true: a password instead of the app's identity. Give it as Parameters__postgrespassword, the same
// for every command.
if (builder.Configuration["E2E:PostgresPassword"] == "true")
{
    postgres.WithPasswordAuthentication(password: builder.AddParameter("postgrespassword", secret: true));
}

endpoints?.AddPrivateEndpoint(postgres);

var appdb = postgres.AddDatabase("appdb");

var functions = builder.AddPulumiAzureFunctionsProject($"api{suffix}", group, "../../Functions/Functions.csproj")
    .WithHttpHealthCheck("/")
    .WithExternalHttpEndpoints()
    .WithComputeEnvironment(environment)
    .WithReference(blobs)
    .WithReference(queues)
    .WithReference(messaging)
    .WithReference(cosmos)
    .WaitFor(storage)
    .WaitFor(messaging)
    .WaitFor(cosmos)
    .WithReference(appdb)
    .WaitFor(appdb);

// One instance: the functions record in memory what they received. E2E__Scale=default leaves the scale alone, to see it
// follow the event sources (/flood), and zero also lets it go down to no instance (Container Apps only). /verify no
// longer means anything then.
var scale = builder.Configuration["E2E:Scale"];
if (scale == "zero")
{
    functions.PublishAsPulumiContainerApp(app => app.MinReplicas = 0);
}
else if (scale != "default")
{
    functions.WithPulumiContainerAppScale(minReplicas: 1, maxReplicas: 1);
}

// E2E__HostStorage=own: the Functions host uses an account of the app's choosing instead of the implicit one.
if (builder.Configuration["E2E:HostStorage"] == "own")
{
    var hostStorage = builder.AddPulumiStorage("hoststorage", group).RunAsEmulator();
    functions.WithHostStorage(hostStorage).WaitFor(hostStorage);
}

// An API beside the functions that reads and writes the same databases.
var reader = builder.AddDotnetProject($"reader{suffix}", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(appdb)
    .WaitFor(appdb);
var checks = "appdb";

// To see the app scale, the reader sends to each event source, so that the function app gets no HTTP request.
var flood = scale is "default" or "zero";
if (flood)
{
    reader.WithReference(blobs).WithReference(messaging).WithReference(cosmos).WithEnvironment("E2E__Flood", "true");
}

// No local counterpart, so these are only there when deployed.
if (builder.ExecutionContext.IsPublishMode)
{
    var sql = builder.AddPulumiSql("sql", group);
    endpoints?.AddPrivateEndpoint(sql);
    var sqldb = sql.AddDatabase("sqldb");
    functions.WithReference(sqldb).WaitFor(sqldb);
    reader.WithReference(sqldb).WaitFor(sqldb);
    checks += ",sqldb";

    var eventHubs = builder.AddPulumiEventHubs("eventhubs", group);
    var hub = eventHubs.AddHub("telemetry");
    if (flood)
    {
        reader.WithReference(hub);
    }

    functions.WithReference(eventHubs).WithReference(hub)
        // What /verify has to have tried, so that a missing setting can't pass unnoticed.
        .WithEnvironment("E2E__Checks", "sql,eventhub");
}
else
{
    functions.WithEnvironment("AzureWebJobs.EventHubArrived.Disabled", "true");
}

reader.WithEnvironment("E2E__Checks", checks);

// AKS, with the node size of E2E__VmSize when the subscription has no quota for the default.
IResourceBuilder<AzureKubernetesEnvironmentResource> Cluster()
{
    var cluster = builder.AddPulumiKubernetes("aks", group);
    if (builder.Configuration["E2E:VmSize"] is { Length: > 0 } vmSize)
    {
        cluster.WithSystemNodePool(vmSize);
        cluster.AddNodePool("apps", vmSize);
    }

    return cluster;
}

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class FunctionsAppHost;
