# Sheridan.Aspire.Pulumi.Azure.SignalR

Azure SignalR Service provisioned by Pulumi, a drop-in for `AddAzureSignalR`.

`AddPulumiSignalR` provisions an `azure-native:signalrservice:SignalR` with the official shape: kind `SignalR`, SKU `Free_F1`, local auth disabled, CORS `*` and the `ServiceMode` feature. The connection string is `Endpoint=https://{hostName};AuthType=azure`.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.SignalR
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var signalr = builder.AddPulumiSignalR("signalr", rg)
    .WithSku("Standard_S1")   // Pulumi addition; Free_F1 is the default
    .ConfigureInfrastructure(infra =>
        infra.SignalRService.Set("cors.allowedOrigins", new[] { "https://example.com" }));

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithReference(signalr)
    .WithComputeEnvironment(acaEnv);

builder.Build().Run();
```

## Run locally

`RunAsEmulator` runs the [SignalR emulator](https://learn.microsoft.com/azure/azure-signalr/signalr-howto-emulator) under `aspire run` (Docker or Podman required). **The emulator supports only Serverless mode**, so an app that hosts its own SignalR hubs (the default mode) can't use it. The connection string points at the emulator with a placeholder access key, and apps that reference the service wait until it is healthy. It has no effect in publish mode.

```csharp
var signalr = builder.AddPulumiSignalR("signalr", rg, AzureSignalRServiceMode.Serverless)
    .RunAsEmulator();
```

## Features

- `AddPulumiSignalR("name", AzureSignalRServiceMode.Serverless)` selects the service mode.
- `WithReference` grants the compute environment's identity *SignalR App Server*, and *SignalR REST API Owner* too in Serverless mode; `WithRoleAssignments(signalr, AzureSignalRRole....)` replaces it. Roles given with `WithRoleAssignments` apply with or without `WithReference`.
- Alias: `AddPulumiAzureSignalR`.
- `PublishAsExisting(name, resourceGroup)` (or `AsExisting`) uses an existing SignalR service: it is looked up instead of created, and role assignments are still applied to it. A null `resourceGroup` means the group given when the resource was added, which then has to be `AsExisting`; generation fails without either. `WithSku` is not applied to it. The service mode is not applied either, but still selects the default roles, so pass `AzureSignalRServiceMode.Serverless` for an existing Serverless service. For example, `builder.AddPulumiSignalR("signalr", rg).PublishAsExisting("shared-signalr", "shared-rg")`.

## Notes

- Without `RunAsEmulator` or `RunAsExisting`, referencing it fails under `aspire run`, even after `aspire deploy`.
- Not ported: the `SignalRBuiltInRole` (Azure.Provisioning) overload of `WithRoleAssignments`.

## Existing resources

`AsExisting` / `PublishAsExisting` use it when publishing. `RunAsExisting` uses the deployed one under `aspire run`; it can't be combined with `RunAsEmulator`.

```csharp
builder.AddPulumiSignalR("signalr", rg)
    .PublishAsExisting("shared-signalr", "shared-rg")
    .RunAsExisting("shared-signalr");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.SignalR`](https://www.nuget.org/packages/Aspire.Hosting.Azure.SignalR) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Private endpoint

A private endpoint turns public network access off. The free tier has none, so the service is created as `Standard_S1` (which costs more) unless `Sku` says otherwise. See [private endpoint targets](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#private-endpoint-targets).

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var subnet = builder.AddPulumiVirtualNetwork("vnet", rg).AddSubnet("endpoints", "10.0.2.0/24");
var signalr = builder.AddPulumiSignalR("signalr", rg);
subnet.AddPrivateEndpoint(signalr);
```
