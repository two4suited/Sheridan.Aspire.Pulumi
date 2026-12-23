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
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env");
var cosmos = builder.AddPulumiCosmosDB("cosmos");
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
- in the ESC environment, under `values` > `pulumiConfig`: `<project>:location: westus3`, where `<project>` is the stack's name in the AppHost (`my-app`);
- for one resource: `WithLocation("westus3")`.

`azure-native:location` has no effect, because every resource sets its own location.

The [azure-native provider](https://www.pulumi.com/registry/packages/azure-native/installation-configuration/) signs in to Azure. Locally, run `az login` and it uses the CLI's current subscription (`az account set` changes it). In CI, use OpenID Connect (`ARM_USE_OIDC=true`) or a service principal (`ARM_CLIENT_SECRET`), in both cases with `ARM_CLIENT_ID`, `ARM_TENANT_ID` and `ARM_SUBSCRIPTION_ID`.

## Publish or deploy

```bash
aspire publish   # generate the Pulumi program
aspire deploy    # deploy it
```

`aspire publish` writes `Pulumi.yaml` and `Pulumi.<stack>.yaml`; `aspire deploy` checks `pulumi whoami`, creates the ESC environment and stack if missing, and runs `pulumi up` (with a local backend, `whoami` and ESC are skipped). See [How it works](/Sheridan.Aspire.Pulumi/concepts/how-it-works/).

## Running locally

`aspire run` does not provision anything or read a deployed stack. A resource works locally only through an emulator, container or existing resource (`RunAsEmulator`, `RunAsContainer`, `RunAsExisting` or `RunAsFoundryLocal`, where its package has one). Referencing any other resource fails with `Pulumi project for '<stack>' has not been generated yet`, even after `aspire deploy`. In the AppHost above, use `builder.AddPulumiCosmosDB("cosmos").RunAsEmulator()` to run it locally.
