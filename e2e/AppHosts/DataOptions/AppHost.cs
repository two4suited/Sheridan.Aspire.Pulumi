using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.ContainerRegistry;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.PostgreSQL;
using Sheridan.Aspire.Pulumi.Azure.Redis;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Azure.Storage;

// The options of the data resources that the per-resource AppHosts leave at their defaults (#457, #459 to #463):
// access keys, passwords, other SKUs, Data Lake, chosen roles, and one registry for two environments.
// Deploy only. Set Parameters__pgpassword, and E2E__ClientIp to let your own address reach the SQL server.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-dataopt", "dev");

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

var registry = builder.AddPulumiAzureContainerRegistry("registry", group)
    .WithPurgeTask("0 1 * * *", filter: "purge/.*:.*", keep: 2);
var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group).WithAzureContainerRegistry(registry);
var second = builder.AddPulumiAzureContainerAppEnvironment("env2", group).WithAzureContainerRegistry(registry);

var storage = builder.AddPulumiStorage("storage", group);
var blobs = storage.AddBlobs("blobs");
var queues = storage.AddQueues("queues");
var lake = storage.AddDataLakeFileSystem("lake", "raw-zone");

var cosmos = builder.AddPulumiCosmosDB("cosmos", group).WithAccessKeyAuthentication().WithDefaultAzureSku();
var items = cosmos.AddCosmosDatabase("db").AddContainer("items", "/id");

// Access keys, once with a vault of the package's own and once with the app's.
var vault = builder.AddPulumiAzureKeyVault("vault", group)
    .WithDeployerRoleAssignments(AzureKeyVaultRole.KeyVaultSecretsOfficer);
var managedKeys = builder.AddPulumiAzureManagedRedis("managed-keys", group).WithAccessKeyAuthentication();
var managedOwn = builder.AddPulumiAzureManagedRedis("managed-own", group).WithAccessKeyAuthentication(vault);

var password = builder.AddParameter("pgpassword", secret: true);
var appdb = builder.AddPulumiPostgreSQL("postgres", group)
    .WithPasswordAuthentication(password: password)
    .AddDatabase("appdb");

var sql = builder.AddPulumiSql("sql", group);
if (builder.Configuration["E2E:ClientIp"] is { Length: > 0 } ip)
{
    sql.WithFirewallRule("deployer", ip, ip);
}

var pool = sql.AddElasticPool("pool");
var sqldb = sql.AddDatabase("sqldb").WithElasticPool(pool);

builder.AddDotnetProject("opt-api-a", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(blobs)
    .WithReference(queues)
    .WithReference(lake)
    // Instead of the three default roles.
    .WithRoleAssignments(storage, AzureStorageRole.StorageBlobDataOwner, AzureStorageRole.StorageQueueDataContributor)
    .WithReference(items)
    .WithReference(managedKeys)
    .WithReference(managedOwn)
    .WithReference(appdb)
    .WithReference(sqldb)
    .WithEnvironment("E2E__Checks", "blobs,queues,lake,items,managed-keys,managed-own,appdb,sqldb");

// In the second environment, pulling from the same registry.
builder.AddDotnetProject("opt-web-a", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(second)
    .WithReference(blobs)
    .WithEnvironment("E2E__Checks", "blobs");

builder.Build().Run();
