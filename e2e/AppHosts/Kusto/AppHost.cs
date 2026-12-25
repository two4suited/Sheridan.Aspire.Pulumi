using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Kusto;

// Azure Data Explorer, which this package has no local stand-in for. A cluster costs money every hour.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-kusto-e", "dev");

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
// The smallest there is: one node, no SLA.
var database = builder.AddPulumiKustoCluster("kusto", group)
    .WithSku("Dev(No SLA)_Standard_E2a_v4", "Basic", 1)
    .AddReadWriteDatabase("kustodb")
    .WithCreationScript(".create-merge table Seeded (Id:string)");

var api = builder.AddDotnetProject("api-kusto-e", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment);

if (builder.ExecutionContext.IsPublishMode)
{
    api.WithReference(database).WithEnvironment("E2E__Checks", "kustodb");
}

builder.Build().Run();
