using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppConfiguration;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.ServiceBus;
using Sheridan.Aspire.Pulumi.Azure.Storage;

var builder = DistributedApplication.CreateBuilder(args);

// Every resource here is one that AppHosts/Shared made, taken with AsExisting from its group (#491). Set
// E2E__Existing__<Storage|ServiceBus|KeyVault|AppConfiguration> to the names Azure shows there.
var stack = builder.AddPulumiStack("e2e-existing", "dev");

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

var sharedGroup = builder.Configuration["E2E:Existing:Group"] ?? "e2e-shared-shared-dev";
string Name(string key) => builder.Configuration[$"E2E:Existing:{key}"] is { Length: > 0 } name ? name : $"e2e-unset-{key.ToLowerInvariant()}";

var storage = builder.AddPulumiStorage("storage", group).AsExisting(Name("Storage"), sharedGroup);
var blobs = storage.AddBlobs("blobs");
var bus = builder.AddPulumiAzureServiceBus("messaging", group).AsExisting(Name("ServiceBus"), sharedGroup);
// The entities are this app's own, added to the shared namespace: the ones the "messaging" check uses.
bus.AddServiceBusQueue("orders");
bus.AddServiceBusTopic("events")
    .AddServiceBusSubscription("audit")
    .WithProperties(subscription => subscription.Rules.Add(new("keep") { CorrelationFilter = { Subject = "keep" } }));
var vault = builder.AddPulumiAzureKeyVault("vault", group).AsExisting(Name("KeyVault"), sharedGroup);
var config = builder.AddPulumiAzureAppConfiguration("appconfig", group).AsExisting(Name("AppConfiguration"), sharedGroup);

var api = builder.AddDotnetProject("api", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(blobs)
    .WithReference(bus);

if (builder.ExecutionContext.IsPublishMode)
{
    api.WithReference(vault).WithReference(config).WithEnvironment("E2E__Checks", "blobs,messaging,vault,appconfig");
}
else
{
    // Storage and Service Bus can use the shared resources locally too, with your own sign-in.
    storage.RunAsExisting(Name("Storage"), sharedGroup);
    bus.RunAsExisting($"https://{Name("ServiceBus")}.servicebus.windows.net:443/");
    api.WithEnvironment("E2E__Checks", "blobs,messaging");
}

builder.Build().Run();
