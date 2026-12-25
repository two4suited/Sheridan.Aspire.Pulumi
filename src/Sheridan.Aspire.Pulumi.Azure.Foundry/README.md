# Sheridan.Aspire.Pulumi.Azure.Foundry

Microsoft Foundry (AI Foundry) accounts, projects, deployments, agents and toolboxes provisioned by Pulumi.

`AddPulumiFoundry` ports `AddFoundry` from `Aspire.Hosting.Foundry`: an `AIServices` account with a capability host, model deployments from the catalog, projects with connections, and Foundry data-plane objects (prompt agents and toolboxes) deployed by pipeline steps.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.Foundry
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var foundry = builder.AddPulumiFoundry("foundry", rg);
var chat = foundry.AddDeployment("chat", FoundryModel.OpenAI.Gpt4o);
var project = foundry.AddProject("agents");

var codeInterpreter = project.AddCodeInterpreterTool("code");
project.AddPromptAgent("helper", chat, "You are a helpful assistant.")
    .WithTool(codeInterpreter);

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithReference(chat);

builder.Build().Run();
```

### AI Search tools

An AI Search tool uses the service's default query type, `vector_semantic_hybrid`, which fails on an index without an integrated vectorizer. For such an index, say which query to run; `TopK` and `Filter` (OData) can be set too.

```csharp
var options = new FoundryAISearchToolOptions { QueryType = AzureAISearchQueryKind.Simple, TopK = 5 };   // Azure.AI.Extensions.OpenAI

var docs = project.AddAISearchTool("docs-search", "docs", options).WithReference(search);
project.AddToolbox("box").WithAISearchTool("manuals", search, "docs", "Product manuals", options);   // the description may be null
```

### Azure Function tool

`AddAzureFunctionTool` takes an `AzureFunctionToolOptions`; every property is required and must not be empty.

```csharp
var weather = project.AddAzureFunctionTool("weather-tool", new AzureFunctionToolOptions
{
    FunctionName = "get_weather",
    Description = "Gets the weather for a city.",
    ParametersJson = """{"type":"object","properties":{"city":{"type":"string"}}}""",
    InputQueueEndpoint = "https://<account>.queue.core.windows.net",
    InputQueueName = "weather-input",
    OutputQueueEndpoint = "https://<account>.queue.core.windows.net",
    OutputQueueName = "weather-output"
});

project.AddPromptAgent("forecaster", chat).WithTool(weather);
```

The positional `AddAzureFunctionTool(name, functionName, description, parameters, ...)` overloads are `[Obsolete]` and will be removed in a future release. `AzureFunctionToolResource` now rejects null or empty arguments.

## Features

- Account: `AIServices` (S0, system-assigned identity, local auth disabled) plus a `foundry-caphost` account capability host, matching the generated Bicep.
- The account's name is its custom sub-domain (`{app}-{resource}-{stack}`, see the [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/)), because Foundry's toolboxes look for `<account name>.openai.azure.com`. `WithAzureName(AzureNameKind.CognitiveServicesAccount, ...)` chooses another name, which breaks the web search tool of a toolbox unless it matches the sub-domain.
- `AddCapabilityHost` grants the project identity *Storage Blob Data Contributor*, *Search Service Contributor*, *Search Index Data Contributor*, the Cosmos DB data role *Data Contributor* and the Azure role *Cosmos DB Operator*, on the resources it is wired to.
- Deployments from `FoundryModel` or by name; projects with Application Insights, `WithKeyVault`, `AddConnection(storage | cosmos | search | containerRegistry)`, `AddBingGroundingConnection` and `AddCapabilityHost(...)`.
- The `FoundryModel` catalog is that of `Aspire.Hosting.Foundry` 17.0.2-preview without the Foundry Local models, plus `Meta.MuseSpark`, which upstream no longer has.
- `PublishAsExisting` / `AsExisting`, private endpoints through the Network package, and `RunAsFoundryLocal(endpoint)` to point run mode at a running Foundry Local service. A deployment is requested from Foundry Local as its model name, or `LocalModelId` when set; use the full model id the service lists (such as `qwen2.5-0.5b-instruct-generic-gpu:4`), since it may not accept the short alias. A null resource group means the group given when the resource was added, which then has to be `AsExisting`; otherwise generating the program fails. An existing account gets no capability host of its own (an account has one); deployments, projects and role assignments are still added to it.
- `WithReference(foundry | deployment | project)` grants *Cognitive Services User* and *Cognitive Services OpenAI User*; `WithRoleAssignments(foundry, FoundryRole....)` replaces that. Roles given with `WithRoleAssignments` apply with or without `WithReference`.
- A referencing app also gets the connection properties of the official integration, as `<NAME>_<PROPERTY>`: an account has `Uri`, `AIInferenceUri` and, with Foundry Local, `Key`; a deployment adds `ModelName` (the deployment name, or the model id with Foundry Local), `Format` and `Version`; a project has `Uri`, `ConnectionString` and `ApplicationInsightsConnectionString`.
- Prompt agents (`AddPromptAgent`) and toolboxes (`AddToolbox`) are data-plane objects: a `deploy-<name>` step creates or reconciles them through the Foundry APIs after the stack deploys, and waits while the endpoint of a new project isn't ready: it retries every 5 seconds for about 5 minutes while the service answers 404 because the project or its subdomain isn't known yet. Other errors fail at once.
- `WithAISearchTool(name, search, indexName)` sends `name` to Foundry as the tool's name. Add a description that agents see with `.WithAISearchTool("manuals", search, "docs", "Product manuals")`.
- `WithMcpTool(name, app.GetEndpoint("https"))` uses the deployed URL of an app in a Container Apps, App Service or Sandboxes environment, and the toolbox is deployed after the app. The endpoint must be external (`WithExternalHttpEndpoints()`). AKS apps only have an in-cluster address: pass the URL of their ingress instead.
- Connecting a project to the same resource more than once (`AddConnection`, AI Search tools, toolboxes) returns one shared connection.
- Alias: `AddPulumiAzureAIFoundry`.

## Notes

- An account that an earlier version deployed keeps its name. Where that differs from its sub-domain (with `WithUniqueNames`, a shortened name, or a sub-domain or account name of your own), `tools/list` of a toolbox with `WithWebSearchTool` still fails on it (`Name or service not known`). Changing the name replaces the account, with its deployments, projects and agents. To accept that, pin both names to one new value: `.WithAzureName(AzureNameKind.CognitiveServicesAccount, "my-foundry").WithAzureName(AzureNameKind.CognitiveServicesSubdomain, "my-foundry")`, and remove any `CustomSubDomainName`.
- If you granted the project identity *Cosmos DB Operator* by hand, remove that role assignment before the next deploy: Azure refuses a second one for the same identity, role and account (`RoleAssignmentExists`).
- If the first deploy of a capability host fails with `does not have authorization to perform action` on Cosmos DB, its roles had not taken effect yet. Wait a few minutes, delete the `Failed` capability host of the project and deploy again.
- An account has one Key Vault connection, so every project that calls `WithKeyVault` must give the same vault.
- On a first deploy, Foundry can refuse a connection ("Foundry could not access your Azure Key Vault") until the account's new *Key Vault Secrets Officer* role on the vault takes effect. `aspire deploy` then waits 30 seconds and runs `pulumi up` again, up to 10 times. If it still fails, check that the vault's network settings let Foundry in.
- Prompt agents with the code interpreter, web search and Bing grounding, and a toolbox with an MCP tool, have been deployed and called, among others (see [the results](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/e2e/results.md)). The deploying principal needs *Azure AI User* on the project.
- Provider gaps: the project capability host cannot set `capabilityHostKind` / `enablePublicHostingEnvironment`, and the Bing grounding key cannot be read with `listKeys()`, so `AddBingGroundingConnection` takes the key as a secret parameter.
- `AddBingGroundingConnection` passes the parameter's value as encrypted stack config. A parameter without a value is read from the secret config entry named after it (`WithConfig("bingKey", value, secret: true)` for a parameter `bing-key`, or ESC). When there are both, **the parameter's value wins**; up to 5.1.0 only the config entry was read.
- Up to 5.1.0 the Bing grounding connection was made on the account, where every call using it failed. It is now a project connection. If a stack already has the account connection, the next deploy fails with `cannot create already existing resource`: delete that connection from the account, then deploy again.
- Not ported: Foundry hosted agents, the Foundry Local model lifecycle, and toolbox run-mode deployment and MCP approval policies.

## Parameters

`AsExisting` and `PublishAsExisting` also take parameters for the name and resource group, so each environment can name its own: see [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

```csharp
resource.AsExisting(builder.AddParameter("existing-name"), builder.AddParameter("existing-group"));
```

## Learn more

- Mirrors the official [`Aspire.Hosting.Foundry`](https://www.nuget.org/packages/Aspire.Hosting.Foundry) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
