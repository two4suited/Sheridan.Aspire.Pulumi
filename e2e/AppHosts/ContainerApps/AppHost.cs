using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.ContainerRegistry;
using Sheridan.Aspire.Pulumi.Azure.Network;

#pragma warning disable ASPIREPROBES001 // WithHttpProbe

// What the Container Apps environment does with the apps in it (#452).
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-aca", "dev");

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

// E2E__Dashboard=false leaves out the dashboard, and E2E__Subnet=true puts the environment in a delegated subnet.
if (builder.Configuration["E2E:Dashboard"] == "false")
{
    environment.WithDashboard(false);
}

if (builder.Configuration["E2E:Subnet"] == "true")
{
    var network = builder.AddPulumiVirtualNetwork("aca-vnet", group);
    environment.WithDelegatedSubnet(network.AddSubnet("apps", "10.0.0.0/23"));
}

// E2E__Existing__<Environment|Registry|Group> put the apps, under other names, into an environment and
// registry that another stack made.
var suffix = "";
if (builder.Configuration["E2E:Existing:Environment"] is { Length: > 0 } existing)
{
    var existingGroup = builder.Configuration["E2E:Existing:Group"];
    environment.AsExisting(existing, existingGroup)
        .WithAzureContainerRegistry(builder.AddPulumiAzureContainerRegistry("acr", group)
            .AsExisting(builder.Configuration["E2E:Existing:Registry"]!, existingGroup));
    suffix = "x";
}

var backend = builder.AddDotnetProject($"aca-backend{suffix}", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithHttpProbe(ProbeType.Startup, "/")
    .WithHttpProbe(ProbeType.Readiness, "/ready")
    .WithHttpProbe(ProbeType.Liveness, "/alive")
    .WithReplicas(2)
    .WithComputeEnvironment(environment);

// A prebuilt image: nothing is built or pushed for it.
var image = builder.AddContainer($"aca-nginx{suffix}", "docker.io/library/nginx", "1.29-alpine")
    .WithHttpEndpoint(targetPort: 80)
    .WithHttpProbe(ProbeType.Readiness, "/")
    .WithPulumiMemoryScaleRule("memory", 80)
    .WithComputeEnvironment(environment);

builder.AddDotnetProject($"aca-web{suffix}", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithReference(backend)
    .WithReference(image.GetEndpoint("http"))
    .WithEnvironment("E2E__Calls", $"aca-backend{suffix},aca-nginx{suffix}")
    .WithEnvironment("E2E__Checks", "secret")
    .WithEnvironment("E2E__Secret", builder.AddParameter("apitoken", secret: true))
    .WithPulumiContainerAppScale(minReplicas: 1, maxReplicas: 4, cooldownPeriod: 60)
    .WithPulumiHttpScaleRule("http", concurrentRequests: 5)
    .WithPulumiCpuScaleRule("cpu", utilizationPercentage: 80)
    .WithComputeEnvironment(environment)
    .WaitFor(backend)
    .WaitFor(image);

builder.AddContainer($"aca-manual{suffix}", "mcr.microsoft.com/cbl-mariner/busybox", "2.0")
    .WithEntrypoint("sh")
    .WithArgs("-c", "echo manual-job-ran")
    .PublishAsPulumiContainerAppJob()
    .WithComputeEnvironment(environment);

builder.AddContainer($"aca-cron{suffix}", "mcr.microsoft.com/cbl-mariner/busybox", "2.0")
    .WithEntrypoint("sh")
    .WithArgs("-c", "echo scheduled-job-ran")
    .PublishAsScheduledPulumiContainerAppJob("*/5 * * * *")
    .WithComputeEnvironment(environment);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class ContainerAppsAppHost;
