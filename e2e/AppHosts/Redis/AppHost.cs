using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Redis;

var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-redis", "dev");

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

var environment = builder.AddPulumiAzureContainerAppEnvironment("env").WithResourceGroup(group);

var managed = builder.AddPulumiAzureManagedRedis("managed").WithResourceGroup(group).RunAsContainer();

var api = builder.AddDotnetProject("api", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(managed)
    .WaitFor(managed);
var checks = "managed";

// Azure refuses to create an Azure Cache for Redis for customers who didn't have one before April 2026,
// so it is deployed only when asked for.
if (!builder.ExecutionContext.IsPublishMode || builder.Configuration["E2E:LegacyRedis"] == "true")
{
    var cache = builder.AddPulumiAzureRedis("cache").WithResourceGroup(group).RunAsContainer();
    api.WithReference(cache).WaitFor(cache);
    checks += ",cache";
}

api.WithEnvironment("E2E__Checks", checks);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class RedisAppHost;
