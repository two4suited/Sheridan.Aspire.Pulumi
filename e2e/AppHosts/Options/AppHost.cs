using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.Storage;

var builder = DistributedApplication.CreateBuilder(args);

// A database and storage, deployed with other than the defaults (#492): E2E__LocalBackend=<folder> keeps the state there,
// E2E__Location picks the region, and the stack is named after the
// Aspire environment (-e, "production" without one) unless --Pulumi:Stack says otherwise.
var stack = builder.AddPulumiStack("e2e-options");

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

if (builder.Configuration["E2E:LocalBackend"] is { Length: > 0 } backend)
{
    stack.WithLocalBackend(backend);
}

var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group);

var storage = builder.AddPulumiStorage("storage", group).RunAsEmulator();
var blobs = storage.AddBlobs("blobs");
var cosmos = builder.AddPulumiCosmosDB("cosmos", group).RunAsEmulator();
var items = cosmos.AddCosmosDatabase("db").AddContainer("items", "/id");

builder.AddDotnetProject("options-api", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(blobs)
    .WithReference(items)
    .WithEnvironment("E2E__Checks", "blobs,items")
    .WaitFor(storage)
    .WaitFor(items);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class OptionsAppHost;
