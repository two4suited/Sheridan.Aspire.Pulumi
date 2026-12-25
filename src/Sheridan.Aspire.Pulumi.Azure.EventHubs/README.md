# Sheridan.Aspire.Pulumi.Azure.EventHubs

Azure Event Hubs provisioned by Pulumi, a drop-in for `AddAzureEventHubs`.

`AddPulumiEventHubs` provisions an Event Hubs namespace with the hubs and consumer groups you add.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.EventHubs
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var eventHubs = builder.AddPulumiEventHubs("events", rg);
var hub = eventHubs.AddHub("telemetry");
hub.AddConsumerGroup("processor");

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithReference(eventHubs);

builder.Build().Run();
```

## Run locally

`RunAsEmulator` runs the [Event Hubs emulator](https://learn.microsoft.com/azure/event-hubs/overview-emulator) and the Azurite container it stores data in under `aspire run` (Docker or Podman required). The hubs and consumer groups you add, before or after the call, are written to the emulator's `Config.json`; a hub without a partition count gets one partition. The emulator needs at least one hub: without one its container fails to start. Connection strings carry the emulator's shared key, and apps that reference them wait until it is healthy. It has no effect in publish mode. The container is started with `ACCEPT_EULA=Y`, so running it accepts the emulator's license terms.

```csharp
var eventHubs = builder.AddPulumiEventHubs("events", rg)
    .RunAsEmulator(emulator => emulator.WithHostPort(5672));
eventHubs.AddHub("telemetry").AddConsumerGroup("processor");
```

- `WithHostPort(port)` fixes the AMQP port.
- `WithConfiguration(json => ...)` edits the generated `Config.json`; `WithConfigurationFile(path)` replaces it with your own.

## Features

- `AddHub(name, hubName?)` and `AddConsumerGroup(name, groupName?)`; `WithProperties(...)` tunes a hub.
- Connection strings have the shapes the Aspire client expects: the bare endpoint for the namespace (`https://<name>.servicebus.windows.net:443/`; set the hub name in the client's settings), and `Endpoint=...;EntityPath=<hub>[;ConsumerGroup=<group>]` for a hub or consumer group.
- `WithSku` sets the namespace SKU (on `Basic`, hubs keep events for 1 day, the most it allows, and there are no consumer groups besides `$Default`; on an existing `Basic` namespace, set `messageRetentionInDays` to 1 with `ConfigureInfrastructure`); `WithRoleAssignments(...)` uses `AzureEventHubsRole`. Roles given with `WithRoleAssignments` apply with or without `WithReference`.
- Alias: `AddPulumiAzureEventHubs` (and `AddEventHub` for hubs).
- `WithNetworkSecurityPerimeter(nsp)` (`Sheridan.Aspire.Pulumi.Azure.Network`) in Enforced mode, the default, sets `publicNetworkAccess: SecuredByPerimeter` on a namespace created here, so only the perimeter's access rules allow public traffic. Learning mode and existing resources are not modified; `ConfigureInfrastructure` overrides it. See the [Network README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#associating-resources-with-a-perimeter).
- `PublishAsExisting(name, resourceGroup)` (or `AsExisting`) uses an existing Event Hubs namespace: it is looked up instead of created, and role assignments and hubs are still applied to it. A null `resourceGroup` means the group given when the resource was added, which then has to be `AsExisting`; generation fails without either. `WithSku` is not applied to it. For example, `builder.AddPulumiEventHubs("events", rg).PublishAsExisting("shared-events", "shared-rg")`.

## Notes

- Without `RunAsEmulator` or `RunAsExisting`, referencing it fails under `aspire run`, even after `aspire deploy`.
- Not ported: the emulator's `WithDataVolume`, `WithDataBindMount` and `WithGatewayPort`, which upstream marks obsolete.

## Existing resources

`AsExisting` / `PublishAsExisting` use it when publishing. `RunAsExisting` uses the deployed one under `aspire run`; it can't be combined with `RunAsEmulator`.

```csharp
builder.AddPulumiEventHubs("events", rg)
    .PublishAsExisting("shared-events", "shared-rg")
    .RunAsExisting("shared-events");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.EventHubs`](https://www.nuget.org/packages/Aspire.Hosting.Azure.EventHubs) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Private endpoint

A private endpoint turns public network access off. It needs a Standard or Premium namespace. See [private endpoint targets](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#private-endpoint-targets).

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var subnet = builder.AddPulumiVirtualNetwork("vnet", rg).AddSubnet("endpoints", "10.0.2.0/24");
var events = builder.AddPulumiEventHubs("events", rg);
subnet.AddPrivateEndpoint(events);
```
