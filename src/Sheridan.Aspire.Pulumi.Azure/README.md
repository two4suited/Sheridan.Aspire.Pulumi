# Sheridan.Aspire.Pulumi.Azure

Shared Azure abstractions used by the Azure integrations in the Sheridan.Aspire.Pulumi family.

This package holds the small interfaces that let integrations cooperate without referencing each other. Most apps never reference it directly; it is pulled in by compute environments such as Container Apps and App Service.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

// Compute environments (e.g. Container Apps) implement IPulumiManagedIdentityResource,
// so data integrations can grant roles to the identity of the app that references them.
var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers
var cosmos = builder.AddPulumiCosmosDB("cosmos", rg);   // grants the environment identity data access automatically

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithReference(cosmos);

builder.Build().Run();
```

## Features

- `IPulumiManagedIdentityResource`: a resource whose managed identity (principal id, name, client id) other resources in the same stack can grant data-plane roles to.
- `IPulumiWorkloadIdentityEnvironment`: a compute environment whose workloads run as identities of their own (implemented by Sandboxes). `workload.GetManagedIdentities(target)` returns the identities to grant roles on `target` to, for either kind of environment.
- `IPulumiPublicEndpointEnvironment`: a compute environment that can give the Pulumi expression for an app's public host (implemented by Container Apps and App Service), so other resources can point at the deployed app, e.g. Web PubSub event handlers.
- `IPulumiFunctionsBindingSource`: a resource that sets the settings of an Azure Functions trigger or binding connection (implemented by Storage, Service Bus, Event Hubs and Cosmos DB).
- `PulumiContainerAppCustomizationAnnotation`: a hook that lets integrations such as Azure Functions customize the container app a compute environment emits.
- `PulumiFunctionAppAnnotation`: marks an Azure Functions app, for compute environments that create those differently (App Service).

## Notes

- Only types shared across Azure integrations live here. Resource groups, identities and naming are in `Sheridan.Aspire.Pulumi.Azure.Base`.

## Learn more

- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
