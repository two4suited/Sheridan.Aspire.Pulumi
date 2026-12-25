# Sheridan.Aspire.Pulumi.Azure.Redis

Azure Cache for Redis and Azure Managed Redis provisioned by Pulumi, drop-ins for `AddAzureRedis` and `AddAzureManagedRedis`.

`AddPulumiAzureRedis` provisions Azure Cache for Redis (Basic C1, TLS 1.2) and `AddPulumiAzureManagedRedis` provisions Azure Managed Redis (Balanced_B0 with a `default` database on port 10000). Both default to Microsoft Entra authentication with access keys disabled.

**Use `AddPulumiAzureManagedRedis` for anything new.** Azure is retiring Azure Cache for Redis (Basic, Standard and Premium) on September 30, 2028, and since April 1, 2026 customers who did not already have one can't create it, so a deploy of `AddPulumiAzureRedis` is refused for them ([what's new](https://learn.microsoft.com/azure/azure-cache-for-redis/cache-whats-new)).

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.Redis
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var cache = builder.AddPulumiAzureRedis("cache", rg).RunAsContainer();
var managed = builder.AddPulumiAzureManagedRedis("managed", rg)
    .WithAccessKeyAuthentication();   // or pass an AddPulumiAzureKeyVault resource

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithReference(cache);   // ConnectionStrings__cache

builder.Build().Run();
```

## Features

- The hosting compute environment's identity gets the `Data Contributor` access policy on referenced caches.
- `WithAccessKeyAuthentication()` stores the connection string (and the primary key for Managed Redis) in a Key Vault and gives referencing environments *Key Vault Secrets User*. Pulumi keeps them encrypted in the stack's state. Versions up to 3.6.0 did not mark them as secret, so earlier state and update history may hold them as plain text: regenerate the access keys after upgrading if others can read that state.
- With `WithAccessKeyAuthentication(keyVault)` the secrets are written to that vault, in the vault's resource group. It must be bound to the same Pulumi stack.
- `RunAsContainer` runs a local Redis container. The cache shows the state of the container (`Running`, or `FailedToStart` when it fails or stops), and everything that references the cache waits for it.
- `PublishAsExisting` / `AsExisting`, and `WithSku` (Managed Redis). A null resource group means the group given when the resource was added, which then has to be `AsExisting`; otherwise generating the program fails.
- Aliases: `AddPulumiRedis`, `AddPulumiManagedRedis`.

## Notes

- With access keys, the connection string a referencing app sees is the Key Vault secret **URI**, because keys must not appear in stack outputs.
- Not ported: `AsAzureRedis` / `PublishAsAzureRedis` (converting a stock `AddRedis`) and the polyglot variant.

## Existing resources

Both kinds of cache take `AsExisting` / `PublishAsExisting`. `AddPulumiAzureRedis` also takes `RunAsExisting` (not with access key authentication); `AddPulumiAzureManagedRedis` does not, as its host name includes the region.

```csharp
builder.AddPulumiAzureRedis("cache", rg)
    .PublishAsExisting("shared-cache", "shared-rg")
    .RunAsExisting("shared-cache");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.Redis`](https://www.nuget.org/packages/Aspire.Hosting.Azure.Redis) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Private endpoint

A private endpoint turns public network access off. This is Azure Managed Redis; Azure Cache for Redis has no built-in target. See [private endpoint targets](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#private-endpoint-targets).

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var subnet = builder.AddPulumiVirtualNetwork("vnet", rg).AddSubnet("endpoints", "10.0.2.0/24");
var redis = builder.AddPulumiManagedRedis("redis", rg);
subnet.AddPrivateEndpoint(redis);
```
