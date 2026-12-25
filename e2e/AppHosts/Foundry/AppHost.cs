using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.Foundry;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.Search;
using Sheridan.Aspire.Pulumi.Azure.Storage;

// Microsoft Foundry: an account, a model, a project with connections, a prompt agent and a toolbox.
// E2E__Private=true deploys only the account, behind a private endpoint (the agent steps can't reach it from outside).
// E2E__Existing__Foundry and E2E__Existing__ResourceGroup use the account of another stack.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-foundry-e", "dev");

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
var foundry = builder.AddPulumiFoundry("foundry", group);
var existing = builder.Configuration["E2E:Existing:Foundry"];
if (existing is { Length: > 0 })
{
    foundry.AsExisting(existing, builder.Configuration["E2E:Existing:ResourceGroup"]);
}

var chat = foundry.AddDeployment(existing is { Length: > 0 } ? "chat2" : "chat", "gpt-5.4-mini", "2026-03-17", "OpenAI")
    .WithProperties(d => { d.SkuName = "GlobalStandard"; d.SkuCapacity = 20; });

var api = builder.AddDotnetProject("api-foundry-e", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment);
var checks = "llm";

if (builder.Configuration["E2E:Private"] == "true")
{
    var vnet = builder.AddPulumiVirtualNetwork("vnet", group, "10.0.0.0/16");
    var apps = vnet.AddSubnet("apps", "10.0.0.0/23");
    builder.CreateResourceBuilder((AzureContainerAppEnvironmentResource)environment.Resource).WithDelegatedSubnet(apps);
    vnet.AddSubnet("endpoints", "10.0.2.0/24").AddPrivateEndpoint(foundry);
}
else if (existing is not { Length: > 0 })
{
    var storage = builder.AddPulumiAzureStorage("storage", group);
    var cosmos = builder.AddPulumiAzureCosmosDB("cosmos", group);
    var search = builder.AddPulumiSearch("search", group);
    var vault = builder.AddPulumiAzureKeyVault("vault", group);

    var project = foundry.AddProject("agent");
    project.WithKeyVault(vault);
    project.AddConnection(storage);
    project.AddConnection(cosmos);
    project.AddConnection(search);

    var code = project.AddCodeInterpreterTool("code");
    project.AddPromptAgent("helper", chat, "You are a helpful assistant.").WithTool(code);

    var mcp = builder.AddDotnetProject("mcp-foundry-e", "../../TestApi/TestApi.csproj")
        .WithHttpEndpoint()
        .WithExternalHttpEndpoints()
        .WithHttpHealthCheck("/")
        .WithComputeEnvironment(environment)
        .WithEnvironment("E2E__Mcp", "true");
    project.AddToolbox("tools").WithMcpTool("echo", ReferenceExpression.Create($"{mcp.GetEndpoint("http")}/mcp"));

    if (builder.ExecutionContext.IsPublishMode)
    {
        api.WithReference(project).WithEnvironment("E2E__Agent", "helper");
        checks = "llm,agent";
    }
}

if (builder.ExecutionContext.IsPublishMode)
{
    // The check name is the connection name ("chat" is the SignalR check).
    api.WithReference(chat, connectionName: "llm").WithEnvironment("E2E__Checks", checks);
}

builder.Build().Run();
