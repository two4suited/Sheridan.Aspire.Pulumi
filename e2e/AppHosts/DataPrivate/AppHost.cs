using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.PostgreSQL;
using Sheridan.Aspire.Pulumi.Azure.Redis;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Azure.Storage;

// Every data resource that takes one behind a private endpoint, reached from a Container Apps environment in the
// same virtual network (#459 to #463). Deploy only. /verify passes without the endpoints too, so look: public
// network access is off on each of them.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-datapriv", "dev");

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

var vnet = builder.AddPulumiVirtualNetwork("vnet", group, "10.0.0.0/16");
var apps = vnet.AddSubnet("apps", "10.0.0.0/23");
var endpoints = vnet.AddSubnet("endpoints", "10.0.2.0/24");
var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group).WithDelegatedSubnet(apps);

var storage = builder.AddPulumiStorage("storage", group);
var blobs = storage.AddBlobs("blobs");
var queues = storage.AddQueues("queues");
endpoints.AddPrivateEndpoint(blobs);
endpoints.AddPrivateEndpoint(queues);

var cosmos = builder.AddPulumiCosmosDB("cosmos", group);
endpoints.AddPrivateEndpoint(cosmos);
var items = cosmos.AddCosmosDatabase("db").AddContainer("items", "/id");

var managed = builder.AddPulumiAzureManagedRedis("managed", group);
endpoints.AddPrivateEndpoint(managed);

var postgres = builder.AddPulumiPostgreSQL("postgres", group);
endpoints.AddPrivateEndpoint(postgres);
var appdb = postgres.AddDatabase("appdb");

var sql = builder.AddPulumiSql("sql", group);
endpoints.AddPrivateEndpoint(sql);
var sqldb = sql.AddDatabase("sqldb");

builder.AddDotnetProject("priv-api-a", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(blobs)
    .WithReference(queues)
    .WithReference(items)
    .WithReference(managed)
    .WithReference(appdb)
    .WithReference(sqldb)
    .WithEnvironment("E2E__Checks", "blobs,queues,items,managed,appdb,sqldb");

builder.Build().Run();
