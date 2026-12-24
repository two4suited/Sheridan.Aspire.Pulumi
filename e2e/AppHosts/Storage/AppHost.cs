using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Storage;

var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-storage", "dev");

// Storage account names are shared by all of Azure. Set E2E__UniqueName to something of your own to deploy.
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

var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group);

// E2E__RunAsExisting__Storage=<name> with E2E__RunAsExisting__Group runs against that account with your own sign-in instead of
// Azurite (give yourself the blob, queue and table data roles on it first). E2E__Persist=true keeps the emulator's data in a volume and gives it fixed ports.
var storage = builder.AddPulumiStorage("storage", group);
if (builder.Configuration["E2E:RunAsExisting:Storage"] is { Length: > 0 } existing)
{
    storage.AsExisting(existing, builder.Configuration["E2E:RunAsExisting:Group"]).RunAsExisting(existing);
}
else
{
    storage.RunAsEmulator(emulator =>
    {
        if (builder.Configuration["E2E:Persist"] == "true")
        {
            emulator.WithDataVolume("e2e-storage-data").WithBlobPort(11000).WithQueuePort(11001).WithTablePort(11002);
        }
    });
}

var blobs = storage.AddBlobs("blobs");
var queues = storage.AddQueues("queues");
var tables = storage.AddTables("tables");
if (builder.Configuration["E2E:Persist"] == "true")
{
    // Declared ones, which the package creates in Azurite.
    storage.AddBlobContainer("declared-container");
    storage.AddQueue("declared-queue");
}

builder.AddDotnetProject("api", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(blobs)
    .WithReference(queues)
    .WithReference(tables)
    .WithEnvironment("E2E__Checks", "blobs,queues,tables")
    .WaitFor(storage);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class StorageAppHost;
