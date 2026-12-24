using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.Storage;

var builder = DistributedApplication.CreateBuilder(args);

// Identity, network, data and compute in a stack each, so that a role and a delegated subnet are read across stacks (#490).
// The identity stack only has to be ordered: no app can run as an identity of another stack.
IResourceBuilder<PulumiStackResource> Stack(string part)
{
    var stack = builder.AddPulumiStack($"e2e-stacks-{part}", "dev");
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
    return stack;
}

var identity = Stack("identity");
var network = Stack("network");
var data = Stack("data");
var app = Stack("app").DependsOnStack(identity).DependsOnStack(network).DependsOnStack(data);

// A group is in one stack, like the resources in it.
IResourceBuilder<PulumiAzureResourceGroupResource> Group(string name, IResourceBuilder<PulumiStackResource> stack) =>
    builder.AddPulumiAzureResourceGroup(name).WithPulumiStack(stack);

builder.AddPulumiAzureUserAssignedIdentity("extra", Group("identity", identity)).WithPulumiStack(identity);

var vnet = builder.AddPulumiVirtualNetwork("vnet", Group("network", network), "10.0.0.0/16").WithPulumiStack(network);
var subnet = vnet.AddSubnet("aca", "10.0.0.0/23");

var dataGroup = Group("data", data);
var storage = builder.AddPulumiStorage("storage", dataGroup).WithPulumiStack(data).RunAsEmulator();
var blobs = storage.AddBlobs("blobs");
var cosmos = builder.AddPulumiCosmosDB("cosmos", dataGroup).WithPulumiStack(data).RunAsEmulator();
var items = cosmos.AddCosmosDatabase("db").AddContainer("items", "/id");

var environment = builder.AddPulumiAzureContainerAppEnvironment("env", Group("compute", app))
    .WithPulumiStack(app)
    .WithDelegatedSubnet(subnet);

builder.AddDotnetProject("api", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(blobs)
    .WithReference(items)
    .WithEnvironment("E2E__Checks", "blobs,items")
    .WaitFor(storage)
    .WaitFor(items);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class StacksAppHost;
