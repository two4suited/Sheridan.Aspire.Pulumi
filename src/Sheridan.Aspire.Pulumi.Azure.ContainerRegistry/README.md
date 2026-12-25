# Sheridan.Aspire.Pulumi.Azure.ContainerRegistry

Azure Container Registry provisioned by Pulumi, a drop-in for `AddAzureContainerRegistry`.

`AddPulumiAzureContainerRegistry` provisions a registry you can share between compute environments, with an optional scheduled purge task.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.ContainerRegistry
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var registry = builder.AddPulumiAzureContainerRegistry("registry", rg)
    .WithPurgeTask("0 1 * * *", filter: "api:.*", ago: TimeSpan.FromDays(7), keep: 5);

var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg)
    .WithAzureContainerRegistry(registry);

builder.Build().Run();
```

## Features

- `WithPurgeTask(schedule, filter?, ago?, keep)` adds a scheduled `acr purge` task (five-part cron; defaults: filter `.*:.*`, ago `0d`, keep 3). `keep` is the minimum number of newest matching tags retained per repository (`--min-tags`); tags younger than `ago` are retained too, so more than `keep` can remain. The task also deletes untagged manifests in matching repositories (`--untagged --max-untagged-manifests 0`, regardless of age). This is irreversible and can break digest-based pulls and rollbacks.
- `WithRoleAssignments(registry, ...)` grants `AzureContainerRegistryRole` roles on the registry to the identity of what it is called on: a compute resource (its environment's identity unless it has one of its own), a compute environment or a user-assigned identity. A Container Apps environment already has `AcrPull` on its registry, so that role is not assigned a second time.
- Alias: `AddPulumiContainerRegistry`.

## Using an existing registry

`AsExisting` (alias `PublishAsExisting`) looks up a registry created elsewhere with `azure-native:containerregistry:getRegistry` instead of creating one. The name, id and login server outputs work as usual, so `WithRoleAssignments`, `WithAzureContainerRegistry` (Container Apps) and AcrPull keep working. `WithPurgeTask` isn't supported on an existing registry.

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var acr = builder.AddPulumiAzureContainerRegistry("acr", rg)
    .AsExisting("sharedacr", "shared-rg");   // name, resource group
```

`resourceGroupName` is optional, but a group must be resolvable: when omitted, add the resource with a group that is `AsExisting`, otherwise program generation throws. A group passed to `AsExisting` is always the one used for the lookup.

## Parameters

`AsExisting` and `PublishAsExisting` also take parameters for the name and resource group, so each environment can name its own: see [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

```csharp
resource.AsExisting(builder.AddParameter("existing-name"), builder.AddParameter("existing-group"));
```

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.ContainerRegistry`](https://www.nuget.org/packages/Aspire.Hosting.Azure.ContainerRegistry) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Private endpoint

A private endpoint turns public network access off. The registry becomes Premium (which costs more). With public access off, pushing images only works from inside the virtual network, so `aspire deploy` has to run there. A `WithPurgeTask` task runs on shared agents outside the network and is likely refused; give it an agent pool in the network with `ConfigureInfrastructure`, or purge another way. See [private endpoint targets](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#private-endpoint-targets).

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var subnet = builder.AddPulumiVirtualNetwork("vnet", rg).AddSubnet("endpoints", "10.0.2.0/24");
var registry = builder.AddPulumiContainerRegistry("registry", rg);
subnet.AddPrivateEndpoint(registry);
```
