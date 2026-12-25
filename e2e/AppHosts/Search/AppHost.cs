using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.Search;

// Azure AI Search, which has no local stand-in. E2E__Private=true puts it behind a private endpoint.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-search-e", "dev");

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
var search = builder.AddPulumiSearch("search", group).WithSku(builder.Configuration["E2E:Sku"] ?? "basic");

var api = builder.AddDotnetProject("api-search-e", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment);

// With no local stand-in, a reference only works when deploying.
if (builder.ExecutionContext.IsPublishMode)
{
    api.WithReference(search)
        .WithRoleAssignments(search, AzureSearchRole.SearchIndexDataContributor, AzureSearchRole.SearchServiceContributor)
        .WithEnvironment("E2E__Checks", "search");
}

if (builder.Configuration["E2E:Private"] == "true")
{
    var vnet = builder.AddPulumiVirtualNetwork("vnet", group, "10.0.0.0/16");
    var apps = vnet.AddSubnet("apps", "10.0.0.0/23");
    builder.CreateResourceBuilder((AzureContainerAppEnvironmentResource)environment.Resource).WithDelegatedSubnet(apps);
    vnet.AddSubnet("endpoints", "10.0.2.0/24").AddPrivateEndpoint(search);
}

builder.Build().Run();
