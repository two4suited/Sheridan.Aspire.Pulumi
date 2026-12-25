---
title: Quick start
description: Install the packages and deploy an Aspire app with Pulumi.
---

## Install packages

Packages are published to [nuget.org](https://www.nuget.org/profiles/two4suited) when a `vX.Y.Z` tag is pushed, so no extra feed is needed:

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.AppContainers
dotnet add package Sheridan.Aspire.Pulumi.Azure.CosmosDB
```

## Write your AppHost

```csharp
using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base; // AddPulumiAzureResourceGroup

var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev")
    .WithOrganization("my-org")
    .WithUniqueNames("my-org"); // some Azure names are shared by everyone; use something of your own

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);
var cosmos = builder.AddPulumiCosmosDB("cosmos", rg);
cosmos.AddCosmosDatabase("appdb").AddContainer("items", "/id");

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithExternalHttpEndpoints()
    .WithComputeEnvironment(acaEnv)
    .WithReference(cosmos);

builder.Build().Run();
```

`AddDotnetProject` comes from the `Aspire.Hosting.Dotnet` package (Aspire 17) and replaces the now-obsolete `AddProject<Projects.X>`; the path is relative to the AppHost project.

## Region and Azure sign-in

Resources go to **East US** unless you say otherwise, and most can't be moved later, so set the region before the first deploy. The generated program has a `location` config value with the default `eastus`. Change it in one of these ways:

- on the stack: `builder.AddPulumiStack("my-app", "dev").WithConfig("location", "westus3")`;
- in the ESC environment `<project>/<stack>`, under `values` > `pulumiConfig`: `<project>:location: westus3`, where `<project>` is the stack's name in the AppHost (`my-app`) or the one given to `WithProjectName`. ESC needs Pulumi Cloud, the first deploy creates a missing environment empty, so create it beforehand, and `WithConfig` wins over it. `WithConfig` is the simpler way;
- for one resource: `WithLocation("westus3")`.

`azure-native:location` has no effect on the resources these packages create. With a private endpoint on a Container Apps environment, also call `WithLocation` on the environment before `AddPrivateEndpoint` when the location comes from ESC or there are several environments: the private DNS zone has the region in its name.

The [azure-native provider](https://www.pulumi.com/registry/packages/azure-native/installation-configuration/) signs in to Azure. Locally, run `az login` and it uses the CLI's current subscription (`az account set` changes it). In CI, use OpenID Connect (`ARM_USE_OIDC=true`) or a service principal (`ARM_CLIENT_SECRET`), in both cases with `ARM_CLIENT_ID`, `ARM_TENANT_ID` and `ARM_SUBSCRIPTION_ID` (outside GitHub Actions, OpenID Connect also needs `ARM_OIDC_TOKEN` or `ARM_OIDC_TOKEN_FILE_PATH`). Those sign in the provider only. Pushing images runs `az acr login`, so CI needs an Azure CLI login (such as the `azure/login` action) as well.

## Publish or deploy

```bash
aspire publish   # generate the Pulumi program
aspire deploy    # deploy it
```

`aspire publish` writes `Pulumi.yaml` and `Pulumi.<stack>.yaml`; `aspire deploy` checks `pulumi whoami`, creates the ESC environment and stack if missing, and runs `pulumi up` (with a local backend, `whoami` and ESC are skipped). See [How it works](/Sheridan.Aspire.Pulumi/concepts/how-it-works/).

## Running locally

`aspire run` does not provision anything or read a deployed stack, so a value that comes from a stack output, such as a connection string, is not there. Referencing it fails with `Pulumi project for '<stack>' has not been generated yet`, even after `aspire deploy`, and `AsExisting` / `PublishAsExisting` do not change that. These work locally:

- `RunAsEmulator`: Cosmos DB, Storage, Service Bus, Event Hubs, SignalR (Serverless mode only), Web PubSub and App Configuration;
- `RunAsContainer`: Azure SQL, PostgreSQL and Redis;
- [`RunAsExisting`](/Sheridan.Aspire.Pulumi/concepts/existing-resources/#runasexisting): Key Vault, Storage, Service Bus, Event Hubs, Cosmos DB, SQL, PostgreSQL, Azure Cache for Redis, App Configuration, AI Search, SignalR and Web PubSub;
- `RunAsFoundryLocal`: Foundry;
- Entra ID registrations, which take their IDs from configuration or from `AsExistingApplication`.

For any other resource, pass the value only when publishing. In the AppHost above, use `builder.AddPulumiCosmosDB("cosmos", rg).RunAsEmulator()` to run it locally.
