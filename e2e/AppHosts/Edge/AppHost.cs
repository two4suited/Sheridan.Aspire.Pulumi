#pragma warning disable ASPIREPROBES001 // probes are experimental in Aspire
using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.ApiManagement;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.FrontDoor;
using Sheridan.Aspire.Pulumi.Azure.Storage;

// A frontend behind Front Door, calling an API through API Management. Locally the frontend calls the API itself.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-edge", "dev");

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
var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group);

var storage = builder.AddPulumiStorage("storage", group).RunAsEmulator();
var blobs = storage.AddBlobs("blobs");

var api = builder.AddDotnetProject("edgeapi", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpProbe(ProbeType.Readiness, "/")
    .WithComputeEnvironment(environment)
    .WithReference(blobs)
    .WithEnvironment("E2E__Checks", "blobs")
    .WaitFor(storage);

var web = builder.AddDotnetProject("edgeweb", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpProbe(ProbeType.Readiness, "/")
    .WithComputeEnvironment(environment)
    .WaitFor(api);

if (builder.ExecutionContext.IsPublishMode)
{
    var apim = builder.AddPulumiAzureApiManagement("apim", group, new AzureApiManagementOptions
    {
        PublisherEmail = "e2e@example.com",
        PublisherName = "E2E",
        Sku = AzureApiManagementSku.Consumption,
    }).WithPulumiStack(stack);
    apim.AddApi("edge-api", "api", api, subscriptionRequired: false);

    var frontDoor = builder.AddPulumiFrontDoor("frontdoor", group).WithOrigin(web);
    web.WithEnvironment("services__backend__http__0", ReferenceExpression.Create($"{apim.Resource.GatewayUrl}/api"));
}
else
{
    web.WithEnvironment("services__backend__http__0", api.GetEndpoint("http"));
}

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class EdgeAppHost;
