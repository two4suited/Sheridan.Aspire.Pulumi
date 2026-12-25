using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.CognitiveServices;
using Sheridan.Aspire.Pulumi.Azure.Network;

// Azure OpenAI with a chat and an embedding deployment. E2E__Private=true puts it behind a private endpoint.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-openai-e", "dev");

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
var openAI = builder.AddPulumiOpenAI("openai", group);
var chat = openAI.AddDeployment("chat", "gpt-5.4-mini", "2026-03-17")
    .WithProperties(d => { d.SkuName = "GlobalStandard"; d.SkuCapacity = 10; });
var embed = openAI.AddDeployment("embed", "text-embedding-3-small", "1")
    .WithProperties(d => { d.SkuName = "GlobalStandard"; d.SkuCapacity = 10; });

var api = builder.AddDotnetProject("api-openai-e", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment);

if (builder.ExecutionContext.IsPublishMode)
{
    api.WithReference(chat, connectionName: "llm")
        .WithReference(embed)
        .WithRoleAssignments(openAI, AzureOpenAIRole.CognitiveServicesOpenAIUser)
        .WithEnvironment("E2E__Checks", "llm,embed");
}

if (builder.Configuration["E2E:Private"] == "true")
{
    var vnet = builder.AddPulumiVirtualNetwork("vnet", group, "10.0.0.0/16");
    var apps = vnet.AddSubnet("apps", "10.0.0.0/23");
    builder.CreateResourceBuilder((AzureContainerAppEnvironmentResource)environment.Resource).WithDelegatedSubnet(apps);
    vnet.AddSubnet("endpoints", "10.0.2.0/24").AddPrivateEndpoint(openAI);
}

builder.Build().Run();
