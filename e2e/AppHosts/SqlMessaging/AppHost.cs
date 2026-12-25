using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.EventHubs;
using Sheridan.Aspire.Pulumi.Azure.SignalR;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Azure.WebPubSub;

// Azure SQL, Event Hubs, SignalR and Web PubSub: a container and emulators locally, the real resources when deployed.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-sqlmsg", "dev");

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

var sql = builder.AddPulumiSql("sql", group).RunAsContainer().AddDatabase("sqldb");
var telemetry = builder.AddPulumiEventHubs("eventhubs", group).RunAsEmulator().AddHub("telemetry");
// Serverless, so that the API can send and receive without hosting a hub.
var signalR = builder.AddPulumiSignalR("signalr", group, AzureSignalRServiceMode.Serverless).RunAsEmulator();
var webPubSub = builder.AddPulumiWebPubSub("webpubsub", group).RunAsEmulator();

builder.AddDotnetProject("api", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(sql)
    .WithReference(telemetry)
    .WithReference(signalR)
    .WithReference(webPubSub)
    .WithEnvironment("E2E__Checks", "sqldb,telemetry,signalr,webpubsub");

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class SqlMessagingAppHost;
