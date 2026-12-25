using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Entra;

// An app registration made through the azuread provider, in a stack of its own, whose client id the API gets (#477).
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-azuread", "dev");

// Same Pulumi project, so another stack name. Its ESC environment, e2e-azuread/entra-dev, is its own, and the provider
// signs in as the Azure CLI does.
var entraStack = builder.AddPulumiStack("e2e-azuread-entra", "entra-dev").WithProjectName("e2e-azuread");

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
var group = builder.AddPulumiAzureResourceGroup("shared").WithPulumiStack(stack);

var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group).WithPulumiStack(stack);

var registration = builder.AddPulumiAzureAdAppRegistration("azuread-registration").WithPulumiStack(entraStack);

var api = builder.AddDotnetProject("azuread-api", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithEnvironment("E2E__Checks", "appregistration");

if (builder.ExecutionContext.IsPublishMode)
{
    api.WithEnvironment("AzureAd__ClientId", registration.Resource.ClientId);
}
else
{
    // Locally nothing is provisioned: set AzureAd:ClientId to a registration of your own.
    api.WithEnvironment("AzureAd__ClientId", builder.Configuration["AzureAd:ClientId"] ?? "");
}

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class AzureAdAppHost;
