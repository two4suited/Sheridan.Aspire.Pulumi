using System.Text.Json.Nodes;
using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.ServiceBus;

var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-servicebus", "dev");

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

// E2E__CustomEmulator=true: the emulator keeps its state in a SQL Server of the app's own, and WithConfiguration adds the
// queue, which is not declared otherwise, so that the check passes only if that is used. Local runs only.
var custom = builder.Configuration["E2E:CustomEmulator"] == "true" && builder.ExecutionContext.IsRunMode;
var sql = custom ? builder.AddSqlServer("shared-sql") : null;

var messaging = builder.AddPulumiServiceBus("messaging", group).RunAsEmulator(emulator =>
{
    if (sql is not null)
    {
        emulator.WithSqlServer(sql);
        emulator.WithConfiguration(json => json["UserConfig"]!["Namespaces"]![0]!["Queues"]!.AsArray()
            .Add(new JsonObject { ["Name"] = "orders", ["Properties"] = new JsonObject() }));
    }
});
if (!custom)
{
    messaging.AddServiceBusQueue("orders");
}
messaging.AddServiceBusTopic("events")
    .AddServiceBusSubscription("audit")
    .WithProperties(subscription => subscription.Rules.Add(new("keep") { CorrelationFilter = { Subject = "keep" } }));

builder.AddDotnetProject("api", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(messaging)
    .WithEnvironment("E2E__Checks", "messaging")
    .WaitFor(messaging);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class ServiceBusAppHost;
