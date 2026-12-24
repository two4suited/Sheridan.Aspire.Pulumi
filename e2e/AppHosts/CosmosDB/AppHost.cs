using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;

var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-cosmos", "dev");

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

var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group);

// Locally: E2E__Emulator=preview or classic picks another emulator, and E2E__Persist=true keeps its data in a volume
// (with the Data Explorer, which the classic one doesn't have).
var cosmos = builder.AddPulumiCosmosDB("cosmos", group);
var persist = builder.Configuration["E2E:Persist"] == "true";
void Emulator(IResourceBuilder<AzureCosmosDBEmulatorResource> emulator)
{
    if (persist)
    {
        emulator.WithDataVolume(emulator.Resource.IsClassic ? "e2e-cosmos-classic-data" : "e2e-cosmos-data").WithGatewayPort(11081);
        if (!emulator.Resource.IsClassic)
        {
            emulator.WithDataExplorer(11234);
        }
    }
}

_ = builder.Configuration["E2E:Emulator"] switch
{
    "preview" => cosmos.RunAsPreviewEmulator(Emulator),
    "classic" => cosmos.RunAsClassicEmulator(Emulator),
    _ => cosmos.RunAsEmulator(Emulator),
};
var items = cosmos.AddCosmosDatabase("db").AddContainer("items", "/id");

builder.AddDotnetProject("api", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(items)
    .WithEnvironment("E2E__Checks", "items")
    .WaitFor(items);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class CosmosDBAppHost;
