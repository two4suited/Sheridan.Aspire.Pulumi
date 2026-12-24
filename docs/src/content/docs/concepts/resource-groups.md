---
title: Resource groups
description: Every Azure resource is placed in a resource group you give it, and how to upgrade a deployed app to v4.
sidebar:
  order: 4
---

Every `AddPulumiX` that provisions an Azure resource takes its resource group, right after the name. No package creates a
group of its own.

```csharp
using Sheridan.Aspire.Pulumi.Azure.Base;

var rg = builder.AddPulumiAzureResourceGroup("shared");

var cosmos = builder.AddPulumiCosmosDB("cosmos", rg);
var storage = builder.AddPulumiStorage("storage", rg);
```

For a group that already exists, say so. It is only referred to by name, never created, changed or deleted:

```csharp
var rg = builder.AddPulumiAzureResourceGroup("platform").AsExisting("platform-rg");
```

- A group that Pulumi provisions and the resources in it belong to the same stack. With several stacks, add a group per stack and bind it with `WithPulumiStack`. An existing group can be used from any stack.
- Private DNS zones, private endpoints and the network security group that subnet rules create go in their virtual network's group. `WithResourceGroup(rg)` moves one.
- `AddPulumiAzureFunctionsProject` uses the group for the implicit host storage account. The app itself is deployed with its compute environment.
- For an existing resource (`AsExisting` / `PublishAsExisting`), pass its resource group name, or add it with a group that is `AsExisting`.

## Upgrading a deployed app from v3

:::danger
A resource group is part of an Azure resource's ID. **Moving a deployed resource into another group replaces it, and its data
is lost.** Keep the groups you have, as below, and read the output of `pulumi preview` before you deploy: it must show no
replacement or deletion.
:::

Until v3, a resource that was given no group created one for itself. To keep a deployed app as it is, declare that group: name
it `<resource name>-rg`.

```csharp
// v3
var cosmos = builder.AddPulumiCosmosDB("cosmos");

// v4, the same Azure resources
var cosmos = builder.AddPulumiCosmosDB("cosmos", builder.AddPulumiAzureResourceGroup("cosmos-rg"));
```

The new group has the Pulumi name and the Azure name of the old one, so the generated resources are the same. The program only
gains the group's name and ID outputs.

- **Pinned group name:** `WithAzureName(AzureNameKind.ResourceGroup, "x")` moves from the resource to its group, without a suffix.
- **Location:** a group had its resource's location, so repeat a resource's `WithLocation` on its group. Private DNS zones, private endpoints and rule-created network security groups had their virtual network's location, so their groups need the network's `WithLocation` too. A group whose location changes is replaced, with everything in it.
- **Existing Container Apps environment or AKS cluster:** what was added to it (apps, identity, registry) was still in a group of its own. Keep that group by passing `<name>-rg` to `AddPulumiX`, not the existing environment's or cluster's group.
- **Long names:** a generated name that was shortened with a hash differs. Pin the old one on the group with `WithAzureName`; `pulumi stack export` shows it.
- **Shared group already:** replace `.WithResourceGroup(rg)` by passing `rg` to `AddPulumiX`.
- **`WithExistingResourceGroup("x")`** is now `builder.AddPulumiAzureResourceGroup(...).AsExisting("x")`.
- **Functions host storage:** its group is `funcstorage<hash>-rg`, after the resource name that `pulumi stack export` shows.

The private networking resources had groups of their own too. Declare them the same way, adding the virtual network's `.WithLocation(...)` to each group if it has one:

```csharp
builder.GetOrCreatePrivateDnsZone("privatelink.blob.core.windows.net", vnet.Resource)
    .WithResourceGroup(builder.AddPulumiAzureResourceGroup("privatelink-blob-core-windows-net-rg"));

// The endpoint of 'blobs' in the subnet 'pe' is named 'pe-blobs-pe'.
peSubnet.AddPrivateEndpoint(blobs).WithResourceGroup(builder.AddPulumiAzureResourceGroup("pe-blobs-pe-rg"));

// The network security group that AllowInbound and the other rules create for the subnet 'pe'.
builder.CreateResourceBuilder(peSubnet.Resource.NetworkSecurityGroup!)
    .WithResourceGroup(builder.AddPulumiAzureResourceGroup("pe-nsg-rg"));
```

### Private Azure SQL

A server with a private endpoint and no `WithResourceGroup` also had, for its deployment script, a storage account, a files
endpoint, a network security group and the `privatelink.file.core.windows.net` zone, each in a group of its own. **Declare
the storage account**, so that it keeps its group: the name is `<server name>-store` for a server name of up to 10 characters,
and otherwise the one `pulumi stack export` shows.

```csharp
var storeRg = builder.AddPulumiAzureResourceGroup("sql-store-rg");
sql.WithAdminDeploymentScriptStorage(builder.AddPulumiAzureStorage("sql-store", storeRg));

builder.GetOrCreatePrivateDnsZone("privatelink.file.core.windows.net", vnet.Resource)
    .WithResourceGroup(builder.AddPulumiAzureResourceGroup("privatelink-file-core-windows-net-rg"));
```

As above, the storage account and both groups need the virtual network's `WithLocation`, if it has one. The files endpoint and
the network security group can't be declared, so they are recreated in the virtual network's group. They hold no data, and are
the one replacement to expect in the preview. A server that was in a shared group keeps everything there if you pass that group.

:::caution
Do not keep an old group by marking it `AsExisting`. Pulumi would see its own group resource leave the program and delete the
Azure group, with everything in it.
:::
