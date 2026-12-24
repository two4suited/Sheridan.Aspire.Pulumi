#pragma warning disable ASPIREPROBES001 // probes are experimental in Aspire
using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Storage;

// The App Service environment with its defaults changed: the plan's SKU, no dashboard, its own Application Insights,
// a prebuilt container image and a secret parameter.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-appsvc-options", "dev");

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

var environment = builder.AddPulumiAzureAppServiceEnvironment("appsvc", group)
    .WithSku("B1", "Basic")
    .WithDashboard(false)
    .WithAzureApplicationInsights();

var storage = builder.AddPulumiStorage("storage", group).RunAsEmulator();
var blobs = storage.AddBlobs("blobs");

// Set Parameters__apikey to any made-up value. It must not be in the generated Pulumi.yaml.
var apiKey = builder.AddParameter("apikey", secret: true);

builder.AddDotnetProject("optionsapi", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpProbe(ProbeType.Readiness, "/")
    .WithComputeEnvironment(environment)
    .WithReference(blobs)
    .WithEnvironment("E2E__Checks", "blobs")
    .WithEnvironment("E2E__ApiKey", apiKey)
    .WaitFor(storage);

// An image that already exists, so nothing is built or pushed for it.
builder.AddContainer("sample", "mcr.microsoft.com/dotnet/samples", "aspnetapp")
    .WithHttpEndpoint(targetPort: 8080)
    .WithExternalHttpEndpoints()
    .WithHttpProbe(ProbeType.Liveness, "/healthz")
    .WithComputeEnvironment(environment);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class AppServiceOptionsAppHost;
