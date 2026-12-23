using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Redis;

var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-redis", "dev");

// Some Azure names are shared by everyone. Set E2E__UniqueName to something of your own to deploy.
if (builder.Configuration["E2E:UniqueName"] is { Length: > 0 } uniqueName)
{
    stack.WithUniqueNames(uniqueName);
}

var environment = builder.AddPulumiAzureContainerAppEnvironment("env");

var cache = builder.AddPulumiAzureRedis("cache").RunAsContainer();
var managed = builder.AddPulumiAzureManagedRedis("managed").RunAsContainer();

builder.AddDotnetProject("api", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(cache)
    .WithReference(managed)
    .WithEnvironment("E2E__Checks", "cache,managed")
    .WaitFor(cache)
    .WaitFor(managed);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class RedisAppHost;
