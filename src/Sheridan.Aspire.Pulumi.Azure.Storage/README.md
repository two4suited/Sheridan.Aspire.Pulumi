# Sheridan.Aspire.Pulumi.Azure.Storage

Azure Storage (blobs, queues, tables) provisioned by Pulumi, a drop-in for `AddAzureStorage`.

`AddPulumiStorage` provisions a StorageV2 / Standard_GRS / TLS 1.2 account with shared-key access disabled, matching the Bicep the official integration generates.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.Storage
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var storage = builder.AddPulumiStorage("storage", rg)
    .RunAsEmulator();   // Azurite for `aspire run`
var blobs = storage.AddBlobs("blobs");
blobs.AddBlobContainer("uploads");
storage.AddQueues("queues").AddQueue("jobs");

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithReference(blobs);

builder.Build().Run();
```

## Features

- `AddBlobs`, `AddQueues`, `AddTables`, `AddBlobContainer` and `AddQueue` mirror the official API.
- `WithReference(blobs)` (or the queue, table or container resources) grants the compute environment's identity the matching *Storage Blob/Queue/Table Data Contributor* role. `WaitFor` alone grants no role, here or in the other data integrations; an app that relied on it needs `WithReference` or `WithRoleAssignments`, or it loses the role at the next deploy.
- The storage account name is `{app}-{resource}-{stack}` without the hyphens (storage account names allow none), shortened and hashed when longer than 24 characters. The name is global (`WithUniqueNames` on the stack adds a hash of your own to it), and changing it replaces the account: pin one with `WithAzureName(AzureNameKind.StorageAccount, "mystorage")`. See the [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/). Alias: `AddPulumiAzureStorage`.
- `WithNetworkSecurityPerimeter(nsp)` (`Sheridan.Aspire.Pulumi.Azure.Network`) in Enforced mode, the default, sets `publicNetworkAccess: SecuredByPerimeter` on an account created here, so only the perimeter's access rules allow public traffic. Learning mode and existing resources are not modified; `ConfigureInfrastructure` overrides it. See the [Network README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#associating-resources-with-a-perimeter).
- Dashboard: with `RunAsEmulator` or `RunAsExisting` the account and every child show `Running` (or `FailedToStart`) instead of `Unknown`. Icons match the official integration (account `HardDrive`, blob service `DocumentMultiple`, queue service and queues `Mail`, table service `TableSimple`, containers and file systems `FolderOpen`). The account, blob service, queue service, containers and queues have health checks (the official `AspNetCore.HealthChecks.Azure.Storage.*` ones), so `WaitFor(...)` works on them; tables and Data Lake resources have none, like upstream. In a deployed-stack run (neither emulator nor `RunAsExisting`) nothing publishes a state for the resources, so they stay `Unknown` and an explicit `WaitFor` on a child would never complete.

## Data Lake and role assignments

```csharp
var lake = storage.AddDataLake("lake");                       // enables the account's hierarchical namespace
var raw  = storage.AddDataLakeFileSystem("raw", "raw-zone");  // fileSystemName defaults to the resource name

builder.AddDotnetProject("etl", "../Etl/Etl.csproj")
    .WithReference(raw)   // Endpoint=<dfs endpoint>;FileSystemName=raw-zone
    .WithRoleAssignments(storage, AzureStorageRole.StorageBlobDataOwner);
```

- `AddDataLake` / `AddDataLakeFileSystem` mirror the official API. File systems are provisioned as `azure-native:storage:BlobContainer`s of an account created with `isHnsEnabled: true`; `AddDataLakeFileSystem` adds a `{storage name}-data-lake` service when `AddDataLake` was not called. The emulator does not support Data Lake, so `RunAsEmulator` and the Data Lake calls throw if combined (as upstream).
- `WithRoleAssignments(storage, params AzureStorageRole[])` replaces the default *Storage Blob/Queue/Table Data Contributor* assignments for the compute environment identity hosting the annotated resource (no roles means no assignment). `AzureStorageRole` is public here and has the same members as the official enum. Without it, referencing the account grants all three contributor roles, and referencing a child (blob service or container, Data Lake or file system, queue service or queue, table service) grants only the matching one.
- There is no table child resource: upstream has `AddTables` but no `AddTable`, and so does this package.

## Azurite emulator

`RunAsEmulator` runs Azurite (`mcr.microsoft.com/azure-storage/azurite`, pinned to the tag the official integration uses) in `aspire run` instead of the Pulumi-provisioned account. It has no effect when publishing. The container is started with the same arguments as the official integration (`azurite -l /data --blobHost 0.0.0.0 --queueHost 0.0.0.0 --tableHost 0.0.0.0 --disableProductStyleUrl --skipApiVersionCheck`), so recent `Azure.Storage` SDKs are not rejected with "API version not supported".

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var storage = builder.AddPulumiStorage("storage", rg)
    .RunAsEmulator(emulator => emulator
        .WithDataVolume()            // or WithDataBindMount(".azurite/storage")
        .WithBlobPort(10000)
        .WithQueuePort(10001)
        .WithTablePort(10002));
```

`configureContainer` receives an `IResourceBuilder<AzureStorageEmulatorResource>` with:

- `WithDataVolume(name?, isReadOnly)` / `WithDataBindMount(path?, isReadOnly)`: persist `/data` between runs (default bind-mount path `.azurite/{storage name}`). Use one or the other: Aspire 17 throws if a volume and a bind mount target the same path.
- `WithBlobPort(port)` / `WithQueuePort(port)` / `WithTablePort(port)`: fixed host ports (random otherwise).
- `WithApiVersionCheck(enable = true)`: remove `--skipApiVersionCheck` so Azurite validates the requested API version. Note this differs from the official integration, whose implementation adds the flag when `enable` is `true`, contradicting its documentation. With the check on, a client in your app must also ask for a version the pinned Azurite accepts: `Azure.Storage.Blobs` 12.30 defaults to a newer one, so set `BlobClientOptions.ServiceVersion.V2026_06_06` or earlier.

### Declared containers and queues are created in Azurite

The connection string of a container or queue is the full Azurite connection string, account key included, followed by `ContainerName=<name>;` or `QueueName=<name>;`, as upstream.

Blob containers added with `AddBlobContainer` and queues added with `AddQueue` (also through `AddBlobs(...).AddBlobContainer` / `AddQueues(...).AddQueue`) are created in the emulator with `CreateIfNotExistsAsync` once Azurite is healthy, the way the official `RunAsEmulator` does. The emulator container has a health check, and anything that references the storage account or one of its children waits for the account to be `Running`, i.e. for that creation step to finish. If creation fails, the account and its children are marked `FailedToStart` and the error is written to the account's log.

## Emulator, existing account or deployed account

| Mode | Call | In `aspire run` | When publishing |
| --- | --- | --- | --- |
| Emulator | `RunAsEmulator()` | Azurite container; containers and queues are created in it | Pulumi creates the account |
| Existing | `AsExisting(name, resourceGroup?)` / `PublishAsExisting(...)` plus `RunAsExisting(...)` | the endpoints you supply, nothing to deploy | Pulumi looks the account up (`azure-native:storage:getStorageAccount`) instead of creating it; containers, queues and role assignments are still applied to it |
| Deployed | none | endpoints from the deployed Pulumi stack outputs, so the stack has to be generated and deployed first | Pulumi creates the account |

```csharp
// Publish against a shared account; use the same account when running locally.
var rg = builder.AddPulumiAzureResourceGroup("shared");
var storage = builder.AddPulumiStorage("storage", rg)
    .AsExisting("sharedacct", "shared-rg")   // PublishAsExisting is the same call
    .RunAsExisting("sharedacct");            // or a ParameterResource builder with the account name
```

`RunAsExisting` takes a bare account name, a host such as `sharedacct.blob.core.windows.net`, or a service URL; the account name (and the cloud's endpoint suffix) are taken from it and the blob, queue, table and Data Lake endpoints derived. With a `ParameterResource` the parameter value is the account name. Clients use the developer's Azure credentials (`DefaultAzureCredential`) against the real account, so the account has to grant them a data-plane role. `RunAsExisting(name, resourceGroup?)` accepts the resource group for signature parity with upstream but does not use it. The account-level health check lists blob containers, so the developer needs a data-plane role such as *Storage Blob Data Reader/Contributor* on the account; without one `WaitFor(storage)` never completes. Note that `AsExisting` still applies the `default` blob/queue/table service properties to the shared account (as the official Bicep does), which can reset service-level settings such as CORS. Differences from upstream: roles use the public `AzureStorageRole` enum rather than `StorageBuiltInRole`, and `AsExisting`/`PublishAsExisting` have no `ParameterResource` overloads. `RunAsExisting` and `RunAsEmulator` are mutually exclusive, and `RunAsExisting` has no effect when publishing. Without either, referencing a storage child in `aspire run` fails with `Pulumi project for '...' has not been generated yet`.

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.Storage`](https://www.nuget.org/packages/Aspire.Hosting.Azure.Storage) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Private endpoint

Each storage service has its own endpoint, and any of them turns public network access off for the account. See [private endpoint targets](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#private-endpoint-targets).

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var subnet = builder.AddPulumiVirtualNetwork("vnet", rg).AddSubnet("endpoints", "10.0.2.0/24");
var storage = builder.AddPulumiStorage("storage", rg);
subnet.AddPrivateEndpoint(storage.AddBlobs("blobs"));
subnet.AddPrivateEndpoint(storage.AddQueues("queues"));
```
