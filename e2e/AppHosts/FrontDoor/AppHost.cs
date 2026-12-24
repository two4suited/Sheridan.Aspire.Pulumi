#pragma warning disable ASPIREPROBES001 // probes are experimental in Aspire
using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.FrontDoor;

// Front Door in front of two origins: an app on Container Apps and one on App Service.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-frontdoor", "dev");

// The registry and web app names are shared by all of Azure. Set E2E__UniqueName to something of your own to deploy.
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

var containerApps = builder.AddPulumiAzureContainerAppEnvironment("env", group);
var appService = builder.AddPulumiAzureAppServiceEnvironment("appsvc", group).WithDashboard(false);

var onContainerApps = builder.AddDotnetProject("fdaca", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpProbe(ProbeType.Readiness, "/")
    .WithComputeEnvironment(containerApps);

var onAppService = builder.AddDotnetProject("fdsite", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpProbe(ProbeType.Readiness, "/")
    .WithComputeEnvironment(appService);

var frontDoor = builder.AddPulumiFrontDoor("frontdoor", group)
    .WithOrigin(onContainerApps)
    .WithOrigin(onAppService);

// Private Link to both: Premium Front Door, and no public access to the apps. Each connection has to be approved.
if (bool.TryParse(builder.Configuration["E2E:Private"], out var on) && on)
{
    containerApps.WithAzureFrontDoorPrivateLink(frontDoor);
    appService.WithAzureFrontDoorPrivateLink(frontDoor);
}

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class FrontDoorAppHost;
