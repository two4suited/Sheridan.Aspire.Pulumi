# Sheridan.Aspire.Pulumi.Azure.CognitiveServices

Azure OpenAI (Cognitive Services) provisioned by Pulumi, a drop-in for `AddAzureOpenAI`.

`AddPulumiOpenAI` provisions an `OpenAI` Cognitive Services account (S0, local auth disabled) and the model deployments you add.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.CognitiveServices
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var openai = builder.AddPulumiOpenAI("openai", rg);
var chat = openai.AddDeployment("chat", "gpt-4o", "2024-08-06");

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithReference(chat);   // Endpoint=<endpoint>;Deployment=chat

builder.Build().Run();
```

## Features

- `AddDeployment(name, model, version)` with `WithProperties` for `DeploymentName`, `SkuName`, `SkuCapacity` (defaults Standard / 8); deployments are chained with `dependsOn` as in the official Bicep.
- `WithReference(openai)` or `WithReference(deployment)` grants the compute environment's identity *Cognitive Services OpenAI User*; `WithRoleAssignments(openai, AzureOpenAIRole....)` replaces that. Roles given with `WithRoleAssignments` apply with or without `WithReference`.
- A referencing app also gets the connection properties of the official integration, such as `CHAT_URI` and `CHAT_MODELNAME` (an account has `Uri`; a deployment adds `ModelName`, the deployment name).
- Aliases: `AddPulumiAzureOpenAI`, `AddPulumiCognitiveServices`.

## Notes

- The custom sub-domain is `{app}-{resource}-{stack}` (shortened and hashed when longer than 64 characters) instead of Bicep's `uniqueString`; `WithUniqueNames` on the stack adds a hash of your own. Override it with `CustomSubDomainName` or `WithAzureName(AzureNameKind.CognitiveServicesSubdomain, "my-openai")`. See the [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
- A network security perimeter association is not tested.

## Existing resources

`AsExisting` / `PublishAsExisting` look the account up; deployments and role assignments are still applied to it. There is no `RunAsExisting`: the endpoint uses a custom subdomain that the name does not give.

```csharp
builder.AddPulumiOpenAI("openai", rg)
    .AsExisting("shared-openai", "shared-rg");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.CognitiveServices`](https://www.nuget.org/packages/Aspire.Hosting.Azure.CognitiveServices) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Private endpoint

A private endpoint turns public network access off. See [private endpoint targets](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#private-endpoint-targets).

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var subnet = builder.AddPulumiVirtualNetwork("vnet", rg).AddSubnet("endpoints", "10.0.2.0/24");
var openai = builder.AddPulumiOpenAI("openai", rg);
subnet.AddPrivateEndpoint(openai);
```
