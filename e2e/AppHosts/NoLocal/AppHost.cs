using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.CognitiveServices;
using Sheridan.Aspire.Pulumi.Azure.ConnectorNamespace;
using Sheridan.Aspire.Pulumi.Azure.EventHubs;
using Sheridan.Aspire.Pulumi.Azure.Foundry;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Kusto;
using Sheridan.Aspire.Pulumi.Azure.Search;
using Sheridan.Aspire.Pulumi.Azure.SignalR;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Azure.WebPubSub;

// The resources with no emulator or container. Locally they can only be declared: referencing one fails.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-nolocal", "dev");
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

var vault = builder.AddPulumiAzureKeyVault("vault").WithResourceGroup(group);
var sql = builder.AddPulumiSql("sql").WithResourceGroup(group).AddDatabase("sqldb");
var eventHubs = builder.AddPulumiEventHubs("eventhubs").WithResourceGroup(group);
eventHubs.AddHub("telemetry");
var signalR = builder.AddPulumiSignalR("signalr").WithResourceGroup(group);
var webPubSub = builder.AddPulumiWebPubSub("webpubsub").WithResourceGroup(group);
var search = builder.AddPulumiSearch("search").WithResourceGroup(group);
var kusto = builder.AddPulumiKustoCluster("kusto").WithResourceGroup(group).AddReadWriteDatabase("kustodb");
var openAI = builder.AddPulumiOpenAI("openai").WithResourceGroup(group);
var connectors = builder.AddPulumiConnectorNamespace("connectors").WithResourceGroup(group);
var office = connectors.AddConnection("office", "office365");
var foundry = builder.AddPulumiFoundry("foundry").WithResourceGroup(group);

// Starts on its own: nothing it needs comes from a deployment.
builder.AddDotnetProject("api", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment);

// One consumer of each, for the local run test to watch fail. They are not part of a deployment.
if (builder.ExecutionContext.IsRunMode)
{
    Consumer("vault").WithReference(vault);
    Consumer("sqldb").WithReference(sql);
    Consumer("eventhubs").WithReference(eventHubs);
    Consumer("signalr").WithReference(signalR);
    Consumer("webpubsub").WithReference(webPubSub);
    Consumer("search").WithReference(search);
    Consumer("kustodb").WithReference(kusto);
    Consumer("openai").WithReference(openAI);
    Consumer("office").WithReference(office);
    Consumer("foundry").WithReference(foundry);
}

builder.Build().Run();

IResourceBuilder<ExecutableResource> Consumer(string resource) =>
    builder.AddExecutable($"uses-{resource}", "dotnet", ".", "--version");

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class NoLocalAppHost;
