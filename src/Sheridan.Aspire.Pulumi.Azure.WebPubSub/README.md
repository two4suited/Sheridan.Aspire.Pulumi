# Sheridan.Aspire.Pulumi.Azure.WebPubSub

Azure Web PubSub provisioned by Pulumi, a drop-in for `AddAzureWebPubSub`.

`AddPulumiWebPubSub` provisions a Web PubSub service with the official shape (SKU `Free_F1`, local auth disabled) and the hubs you add.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.WebPubSub
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var pubsub = builder.AddPulumiWebPubSub("pubsub", rg).WithPulumiStack(stack);   // Sheridan.Aspire.Pulumi.Azure.Base
var hub = pubsub.AddHub("notifications");

var api = builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithExternalHttpEndpoints()
    .WithReference(hub)
    .WithComputeEnvironment(acaEnv);

// The service calls the deployed app, so the hub is created after it.
hub.AddEventHandler(
    ReferenceExpression.Create($"{api.GetEndpoint("https")}/eventhandler/{{event}}"),
    userEventPattern: "*", systemEvents: ["connected"]);

builder.Build().Run();
```

## Run locally

`RunAsEmulator` runs the Web PubSub emulator under `aspire run` (Docker or Podman required). The hubs and event handlers you add, before or after the call, are configured in it. A handler URL may point at a local app's endpoint; it is resolved to an address the container can reach. Connection strings carry a placeholder access key, and apps that reference the service or a hub wait until the emulator is healthy. It has no effect in publish mode.

```csharp
var pubsub = builder.AddPulumiWebPubSub("pubsub", rg).RunAsEmulator();
var hub = pubsub.AddHub("notifications");
```

The emulator does not support event handler authentication (`authSettings`): its container fails to start when a handler has it.

## Event handler URLs

`AddEventHandler` takes a literal URL or a `ReferenceExpression`. In an expression:

- An endpoint of an app in an Azure Container Apps or App Service environment of the same stack becomes its deployed URL (`https://<ingress FQDN>` or `https://<site host>`). Paths, query strings and the `{hub}` / `{event}` placeholders are kept. Container Apps need external ingress (`WithExternalHttpEndpoints()`); jobs, internal ingress, environments with private link or a private endpoint (public access disabled), apps in another stack and other environments (e.g. AKS) fail when the program is generated.
- A `PulumiOutputReference` of the same stack becomes the expression behind that output. Use this to route through Front Door, for example when the environment is private: `ReferenceExpression.Create($"{frontDoor.Resource.GetEndpointUrl("api")}/eventhandler/")`.
- Other values (parameters, connection strings, ...) are resolved when the program is generated. That includes an output of *another* stack: it does not order the stacks, so generation fails until that stack has been deployed.

## Event patterns and authentication

A handler receives all user events (`userEventPattern: "*"`) unless you pass a pattern. Up to 3.7.0 the pattern was left out by default, so such a handler got no user events.

`authSettings: new() { ManagedIdentityResource = "api://my-handler" }` makes the service send a token of its managed identity to the handler. The service is created without one, so also enable it:

```csharp
pubsub.ConfigureInfrastructure(infra => infra.WebPubSubService.Set("identity", new Dictionary<string, object?> { ["type"] = "SystemAssigned" }));
```

## Deployment order

Each hub is its own `azure-native:webpubsub:WebPubSubHub` resource. Apps that reference a hub only need the service endpoint and hub name, so the order is service, then app, then hub, with no cycle. A hub whose handler points at an app is left out of the `pulumi-provision` step on a first deploy and created by `pulumi-deploy`. On a redeploy it is updated in place; when it depends on an app that is not in the stack's state yet (newly added, or its type changed), the provision step leaves it as it is and `pulumi-deploy` updates it.

A Front Door URL makes the hub wait for the Front Door endpoint, not for the origin app (upstream waits for the app).

## Customizing

```csharp
hub.ConfigureInfrastructure(infra => infra.Hub.Set("properties.anonymousConnectPolicy", "allow"));
```

The service overlay (`pubsub.ConfigureInfrastructure`) exposes `WebPubSubService`. Its `Hubs` property still works but is obsolete: customize each hub on its own builder, as upstream does.

## Features

- `AddHub(name, hubName?)` and `AddEventHandler(urlTemplate, userEventPattern, systemEvents, authSettings)`; `WithSku(...)` overrides the SKU.
- `WithReference` of the service or a hub grants the compute environment's identity *Web PubSub Service Owner*; `WithRoleAssignments(pubsub, AzureWebPubSubRole....)` replaces it. Roles given with `WithRoleAssignments` apply with or without `WithReference`.
- Alias: `AddPulumiAzureWebPubSub`.
- `PublishAsExisting(name, resourceGroup)` (or `AsExisting`) uses an existing Web PubSub service: it is looked up instead of created, and role assignments and hubs are still applied to it. A null `resourceGroup` means the group given when the resource was added, which then has to be `AsExisting`; generation fails without either. `WithSku` is not applied to it. `ConfigureInfrastructure` cannot change it, so enable a managed identity on it yourself if a hub needs one. For example, `builder.AddPulumiWebPubSub("pubsub", rg).PublishAsExisting("shared-pubsub", "shared-rg")`.

## Notes

- Without `RunAsEmulator` or `RunAsExisting`, referencing it fails under `aspire run`, even after `aspire deploy`.

## Existing resources

`AsExisting` / `PublishAsExisting` use it when publishing. `RunAsExisting` uses the deployed one under `aspire run`; it can't be combined with `RunAsEmulator`.

```csharp
builder.AddPulumiWebPubSub("wps", rg)
    .PublishAsExisting("shared-wps", "shared-rg")
    .RunAsExisting("shared-wps");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.WebPubSub`](https://www.nuget.org/packages/Aspire.Hosting.Azure.WebPubSub) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Private endpoint

A private endpoint turns public network access off. The free tier has none, so the service is created as `Standard_S1` (which costs more) unless `Sku` says otherwise. An event handler on an app still needs that app to be reachable from the service. See [private endpoint targets](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#private-endpoint-targets).

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var subnet = builder.AddPulumiVirtualNetwork("vnet", rg).AddSubnet("endpoints", "10.0.2.0/24");
var pubsub = builder.AddPulumiWebPubSub("pubsub", rg);
subnet.AddPrivateEndpoint(pubsub);
```
