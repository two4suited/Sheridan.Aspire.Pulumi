using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.ContainerRegistry;
using Sheridan.Aspire.Pulumi.Azure.Redis;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Azure.Storage;

// Takes the registry, storage account, SQL server and Managed Redis that AppHosts/DataOptions made, with AsExisting
// (#457, #459, #461, #463). Deploy only. Set E2E__Existing__<Registry|Storage|Sql|Redis> to the names Azure shows in
// e2e-dataopt-shared-dev. No database user is made on an existing server: the sqldb check fails until you add the
// environment's identity by hand, as the SQL package README says.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-dataex", "dev");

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

var sharedGroup = builder.Configuration["E2E:Existing:Group"] ?? "e2e-dataopt-shared-dev";
string Name(string key) => builder.Configuration[$"E2E:Existing:{key}"] is { Length: > 0 } name ? name : $"e2eunset{key.ToLowerInvariant()}";

var registry = builder.AddPulumiAzureContainerRegistry("registry", group).AsExisting(Name("Registry"), sharedGroup);
var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group).WithAzureContainerRegistry(registry);

var storage = builder.AddPulumiStorage("storage", group).AsExisting(Name("Storage"), sharedGroup);
var blobs = storage.AddBlobs("blobs");
var managed = builder.AddPulumiAzureManagedRedis("managed", group).AsExisting(Name("Redis"), sharedGroup);
var sqldb = builder.AddPulumiSql("sql", group).AsExisting(Name("Sql"), sharedGroup).AddDatabase("sqldb-ex", "existingdb");

builder.AddDotnetProject("ex-api-a", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(blobs)
    .WithReference(managed)
    .WithReference(sqldb)
    // The environment's identity pulls already; the check pushes a manifest, which needs more.
    .WithRoleAssignments(registry, AzureContainerRegistryRole.AcrPull, AzureContainerRegistryRole.AcrPush)
    .WithEnvironment("E2E__Registry", registry.Resource.RegistryEndpoint)
    .WithEnvironment("E2E__Checks", "blobs,managed,sqldb-ex,acr");

builder.Build().Run();
