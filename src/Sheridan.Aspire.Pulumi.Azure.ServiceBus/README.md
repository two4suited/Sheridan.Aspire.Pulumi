# Sheridan.Aspire.Pulumi.Azure.ServiceBus

Azure Service Bus provisioned by Pulumi, a drop-in for `AddAzureServiceBus`.

`AddPulumiServiceBus` provisions a Standard-SKU namespace with local auth disabled, plus the queues, topics and subscriptions you add.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.ServiceBus
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var sb = builder.AddPulumiServiceBus("messaging", rg);
sb.AddServiceBusQueue("orders").WithProperties(q => q.MaxDeliveryCount = 5);
sb.AddServiceBusTopic("events").AddServiceBusSubscription("audit");

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithReference(sb)
    .WithComputeEnvironment(acaEnv);

builder.Build().Run();
```

## Features

- `AddServiceBusQueue` / `AddServiceBusTopic` / `AddServiceBusSubscription` (and the `AddQueue` / `AddTopic` / `AddSubscription` forms) with `WithProperties(...)`, including `Rules`, which are correlation filters unless you set `FilterType`.
- `WithReference` of the namespace, a queue, a topic or a subscription grants the compute environment's identity *Azure Service Bus Data Owner*; `WithRoleAssignments(sb, AzureServiceBusRole....)` replaces it. Roles given with `WithRoleAssignments` apply with or without `WithReference`.
- Alias: `AddPulumiAzureServiceBus`.
- `WithNetworkSecurityPerimeter(nsp)` (`Sheridan.Aspire.Pulumi.Azure.Network`) in Enforced mode, the default, sets `publicNetworkAccess: SecuredByPerimeter` on a namespace created here, so only the perimeter's access rules allow public traffic. Learning mode and existing resources are not modified; `ConfigureInfrastructure` overrides it. See the [Network README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#associating-resources-with-a-perimeter).

## Using an existing namespace

`AsExisting` (alias `PublishAsExisting`) looks up a namespace created elsewhere (e.g. by another Pulumi stack) with `azure-native:servicebus:getNamespace` instead of creating one. Queues, topics, subscriptions and role assignments are still created inside it, and the endpoint/name outputs work as usual, so `WithReference` and `WithRoleAssignments` are unchanged.

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var sb = builder.AddPulumiServiceBus("messaging", rg)
    .AsExisting("shared-sb", "shared-rg");   // name, resource group
sb.AddServiceBusQueue("orders");
```

`resourceGroupName` is optional, but a group must be resolvable: when omitted, add the resource with a group that is `AsExisting`, otherwise program generation throws. A group passed to `AsExisting` is always the one used for the lookup and the child entities. `ConfigureInfrastructure(...).ServiceBusNamespace` throws for an existing namespace, and `WithSku` is ignored.

## Running locally

Connection values normally come from the deployed stack's outputs, which `aspire run` does not read, so it fails with "Pulumi project ... has not been generated yet", even after `aspire deploy`. Two ways around that:

### Emulator

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var sb = builder.AddPulumiServiceBus("messaging", rg).RunAsEmulator();
sb.AddServiceBusQueue("orders");
sb.AddServiceBusTopic("events").AddServiceBusSubscription("audit");
```

`RunAsEmulator` (run mode only; no effect when publishing) starts the Service Bus emulator plus the SQL Server container it stores state in. Queues, topics, subscriptions and rules declared on the resource are written to the emulator's `Config.json`, and the namespace name in it is the emulator's fixed `sbemulatorns` (the emulator rejects any other), and `WithReference` resolves to the emulator's connection string, so no Pulumi output is read. Consumers should `WaitFor(sb.Resource.Emulator!)` (the emulator is a separate container resource and the SQL Server behind it is slow to start). The optional callback configures the emulator container:

- `WithHostPort(int?)` pins the AMQP port.
- `WithConfigurationFile(path)` supplies your own `Config.json`; `WithConfiguration(json => ...)` edits the generated one (its namespace entry is named `sbemulatorns`, not the resource name, so look it up by that).
- `WithSqlServer()` / `WithSqlServer(sql => sql.WithDataVolume().WithHostPort(14330))` customize the SQL Server container created for the emulator (it can be called several times, callbacks apply in order, and the `tcp` endpoint must be kept); `WithSqlServer(existingSql)` reuses an `IResourceBuilder<SqlServerServerResource>` instead (last call wins). The callback and existing-server forms cannot be combined. The created SQL Server follows the emulator's container lifetime (`WithLifetimeOf`), and the emulator waits for whichever SQL Server it uses.

```csharp
var sql = builder.AddSqlServer("shared-sql");
var rg = builder.AddPulumiAzureResourceGroup("shared");
builder.AddPulumiServiceBus("messaging", rg).RunAsEmulator(e => e.WithSqlServer(sql));
```

Dashboard state: the namespace and every queue, topic and subscription show `MailMultiple`/`Mail` icons and are published as `Running` once the emulator is healthy (it reports healthy after loading `Config.json`), or `FailedToStart` if the emulator fails. Resources that `WithReference` a namespace, queue, topic or subscription wait for that resource to be `Running`. With `RunAsExisting` they are `Running` once the endpoint resolves (`FailedToStart` if it cannot be resolved; a parameter without a value waits until it is entered).

`RunAsEmulator` and `RunAsExisting` are mutually exclusive: calling the second one throws in either order, in run and publish mode alike.

> **Apple Silicon:** the SQL Server image crashes (segfault) under QEMU. Enable Docker Desktop's *Use Rosetta for x86_64/amd64 emulation*.

### Existing namespace

For an `AsExisting` namespace, `RunAsExisting` supplies the endpoint to use when running locally (a string or a parameter; a bare namespace name is expanded to `<name>.servicebus.windows.net`), instead of the deployed stack output:

`AsExisting` and `PublishAsExisting` take parameters too ([existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/)).

```csharp
var endpoint = builder.AddParameter("sb-endpoint");
var rg = builder.AddPulumiAzureResourceGroup("shared");
var sb = builder.AddPulumiServiceBus("messaging", rg)
    .AsExisting("shared-sb", "shared-rg")
    .RunAsExisting(endpoint);   // e.g. shared-sb.servicebus.windows.net
```

The namespace has local auth disabled, so the app authenticates with `DefaultAzureCredential`. In publish mode `RunAsExisting` has no effect.

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.ServiceBus`](https://www.nuget.org/packages/Aspire.Hosting.Azure.ServiceBus) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Private endpoint

A private endpoint turns public network access off. It needs a Premium namespace, which the namespace then is unless `Sku` says otherwise (Premium costs more). Azure cannot change a deployed Standard namespace to Premium in place, so decide before the first deployment or plan a migration. See [private endpoint targets](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#private-endpoint-targets).

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var subnet = builder.AddPulumiVirtualNetwork("vnet", rg).AddSubnet("endpoints", "10.0.2.0/24");
var bus = builder.AddPulumiServiceBus("bus", rg);
subnet.AddPrivateEndpoint(bus);
```
