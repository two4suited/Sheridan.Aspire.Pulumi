using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.ContainerRegistry;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.PostgreSQL;
using Sheridan.Aspire.Pulumi.Azure.ServiceBus;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Azure.Storage;

// An app in a virtual network whose data is behind private endpoints, on Container Apps or AKS.
var builder = DistributedApplication.CreateBuilder(args);

// aca (Container Apps, unless set) or aks. Each has its own stack.
var compute = builder.Configuration["E2E:Compute"] ?? "aca";
if (compute is not ("aca" or "aks"))
{
    throw new InvalidOperationException($"E2E__Compute is '{compute}'. Use aca or aks.");
}

var stack = builder.AddPulumiStack(compute == "aca" ? "e2e-private" : "e2e-private-aks", "dev");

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

var group = builder.AddPulumiAzureResourceGroup("shared");

// AKS uses 10.0.0.0/16 for its services, so the network stays clear of it.
var vnet = builder.AddPulumiVirtualNetwork("vnet", group, "10.1.0.0/16");
var endpoints = vnet.AddSubnet("endpoints", "10.1.32.0/24");

// Set E2E__Endpoints=false to deploy without the endpoints first, and then add them to the deployed resources by
// unsetting it. Service Bus always has one: Azure can't turn the Standard namespace it would otherwise be into Premium.
var privateEndpoints = builder.Configuration["E2E:Endpoints"] != "false";

var storage = builder.AddPulumiStorage("storage", group).RunAsEmulator();
var blobs = storage.AddBlobs("blobs");
var queues = storage.AddQueues("queues");

var cosmos = builder.AddPulumiCosmosDB("cosmos", group).RunAsEmulator();
var items = cosmos.AddCosmosDatabase("db").AddContainer("items", "/id");

var postgres = builder.AddPulumiPostgreSQL("postgres", group).RunAsContainer();
var appdb = postgres.AddDatabase("appdb");

var messaging = builder.AddPulumiServiceBus("messaging", group).RunAsEmulator();
messaging.AddServiceBusQueue("orders");
messaging.AddServiceBusTopic("events")
    .AddServiceBusSubscription("audit")
    .WithProperties(subscription => subscription.Rules.Add(new("keep") { CorrelationFilter = { Subject = "keep" } }));

var api = builder.AddDotnetProject("privapi", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithHttpHealthCheck("/")
    .WithReference(blobs)
    .WithReference(queues)
    .WithReference(items)
    .WithReference(appdb)
    .WithReference(messaging)
    .WaitFor(storage)
    .WaitFor(items)
    .WaitFor(appdb)
    .WaitFor(messaging);
var checks = "blobs,queues,items,appdb,messaging";

// The network is inert locally, and Key Vault, Azure SQL and the registry have no emulator, so these are only there
// when deployed.
if (builder.ExecutionContext.IsPublishMode)
{
    IResourceBuilder<IComputeEnvironmentResource> environment;
    if (compute == "aks")
    {
        var aks = builder.AddPulumiKubernetes("aks", group).WithSubnet(vnet.AddSubnet("aks-subnet", "10.1.0.0/20"));
        // The node size, when the subscription has no quota for the default.
        if (builder.Configuration["E2E:VmSize"] is { Length: > 0 } vmSize)
        {
            aks.WithSystemNodePool(vmSize);
            aks.AddNodePool("apps", vmSize);
        }

        // No gateway: reach the API with kubectl port-forward.
        environment = aks;
    }
    else
    {
        environment = builder.AddPulumiAzureContainerAppEnvironment("env", group)
            .WithDelegatedSubnet(vnet.AddSubnet("apps", "10.1.0.0/23"));
        api.WithExternalHttpEndpoints();
    }

    var vault = builder.AddPulumiAzureKeyVault("vault", group);
    var sql = builder.AddPulumiSql("sql", group);
    var sqldb = sql.AddDatabase("sqldb");
    // A registry of the app's own. The one images are pushed to stays public, or the deployment couldn't push.
    var registry = builder.AddPulumiContainerRegistry("registry", group);
    environment.WithRoleAssignments(registry, AzureContainerRegistryRole.AcrPush, AzureContainerRegistryRole.AcrDelete);

    api.WithComputeEnvironment(environment)
        .WithReference(vault)
        .WithReference(sqldb)
        .WaitFor(sqldb)
        .WithEnvironment("E2E__Registry", $"{registry.Resource.RegistryEndpoint}");
    checks += ",vault,sqldb,registry";

    endpoints.AddPrivateEndpoint(messaging);
    var reached = "messaging";
    if (privateEndpoints)
    {
        endpoints.AddPrivateEndpoint(blobs);
        endpoints.AddPrivateEndpoint(queues);
        endpoints.AddPrivateEndpoint(cosmos);
        endpoints.AddPrivateEndpoint(postgres);
        endpoints.AddPrivateEndpoint(vault);
        endpoints.AddPrivateEndpoint(sql);
        endpoints.AddPrivateEndpoint(registry);
        reached += ",blobs,queues,items,appdb,vault,sqldb,registry";
    }

    // What /verify expects to resolve to a private address.
    api.WithEnvironment("E2E__Private", reached);
    checks += ",private";
}

api.WithEnvironment("E2E__Checks", checks);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class PrivateAppHost;
