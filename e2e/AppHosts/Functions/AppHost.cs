using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.Functions;
using Sheridan.Aspire.Pulumi.Azure.ServiceBus;
using Sheridan.Aspire.Pulumi.Azure.Storage;

var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-functions", "dev");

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

// One resource group for the whole app: <stack name>-shared-<stack>.
var rg = builder.AddPulumiAzureResourceGroup("shared");

var environment = builder.AddPulumiAzureContainerAppEnvironment("env", rg);

var storage = builder.AddPulumiStorage("storage", rg).RunAsEmulator();
var blobs = storage.AddBlobs("blobs");
var queues = storage.AddQueues("queues");

var messaging = builder.AddPulumiServiceBus("messaging", rg).RunAsEmulator();
messaging.AddServiceBusQueue("orders");
messaging.AddServiceBusTopic("events")
    .AddServiceBusSubscription("audit");

var cosmos = builder.AddPulumiCosmosDB("cosmos", rg).RunAsEmulator();
var database = cosmos.AddCosmosDatabase("db");
database.AddContainer("items", "/id");
// The trigger's leases. A managed identity can't create it at run time.
database.AddContainer("leases", "/id");

builder.AddPulumiAzureFunctionsProject("api", rg, "../../Functions/Functions.csproj")
    .WithHttpHealthCheck("/")
    .WithExternalHttpEndpoints()
    .WithComputeEnvironment(environment)
    // One instance: the functions record in memory what they received.
    .WithPulumiContainerAppScale(minReplicas: 1, maxReplicas: 1)
    .WithReference(blobs)
    .WithReference(queues)
    .WithReference(messaging)
    .WithReference(cosmos)
    .WaitFor(storage)
    .WaitFor(messaging)
    .WaitFor(cosmos);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class FunctionsAppHost;
