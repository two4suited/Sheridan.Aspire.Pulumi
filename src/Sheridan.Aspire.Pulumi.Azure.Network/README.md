# Sheridan.Aspire.Pulumi.Azure.Network

Virtual networks, subnets, NAT, private endpoints, private DNS and network security perimeters provisioned by Pulumi.

The Pulumi counterpart of `Aspire.Hosting.Azure.Network`. Build a virtual network, delegate subnets to compute environments, and put PaaS resources behind private endpoints.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.Network
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var vnet = builder.AddPulumiVirtualNetwork("vnet", rg, "10.0.0.0/16");
var acaSubnet = vnet.AddSubnet("aca-subnet", "10.0.0.0/23");
var peSubnet = vnet.AddSubnet("pe-subnet", "10.0.2.0/24");

var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg)
    .WithDelegatedSubnet(acaSubnet);

var foundry = builder.AddPulumiFoundry("foundry", rg);   // Sheridan.Aspire.Pulumi.Azure.Foundry
peSubnet.AddPrivateEndpoint(foundry);   // sets publicNetworkAccess: Disabled and registers the private DNS zones

builder.Build().Run();
```

## Features

- `AddPulumiVirtualNetwork`, `AddSubnet`, `WithServiceDelegation`, `WithDelegatedSubnet`.
- `WithDelegatedSubnet` on a Container Apps environment also delegates the subnet to `Microsoft.App/environments`, which Azure requires. It throws when the subnet is already delegated to another service, or the environment already uses another subnet. For API Management the delegation depends on the SKU: see its README.
- Network security groups (`AddPulumiNetworkSecurityGroup`, `WithSecurityRule`, `AllowInbound` / `DenyInbound` / `AllowOutbound` / `DenyOutbound`), public IPs and NAT gateways.
  - `AllowInbound` and the like create a group for the subnet when it has none. `WithNetworkSecurityGroup` throws after them, because it would discard their rules: call it first, and they add their rules to the given group.
  - Rules of theirs without a `priority` get 100, 200, 300 and so on, 100 above the highest priority in the group, as upstream. Up to 3.7.0 the step was 10. If you mix them with explicit priorities, check after an upgrade that the rules still apply in the order you want. Rules without a `name` get a unique one. Two rules with the same name in a group fail the publish.
  - `AddPulumiNatGateway` creates a Standard, static public IP address when `WithPublicIPAddress` isn't used. In `ConfigureInfrastructure` it is `PublicIPAddress`. The gateway also gets it when you only set `publicIpPrefixes` there: pass an address with `WithPublicIPAddress` to choose it yourself.
- Private endpoints (`AddPrivateEndpoint`), private link targets and private DNS zones (`GetOrCreatePrivateDnsZone`). There is one zone per private link zone name and stack, linked to each virtual network that uses it, as upstream, unless a network [has its own](#one-resource-with-endpoints-in-two-networks). In `ConfigureInfrastructure`, `VirtualNetworkLink` is the first network's link and `VirtualNetworkLinks` has them all. Each link's id is `<zone><network>VnetLink`, so you can reorder networks. Up to 3.9.2 the first network's link was `<zone>VnetLink`: a Pulumi alias renames it without replacing it. Code of yours that names a link by id (`GetResource`, `DependsOn`) has to use the new one, or better `infra.VirtualNetworkLink` / `VirtualNetworkLinks`. Don't change which network comes first in the same deploy that upgrades from 3.9.2 or earlier, or the alias lands on the wrong link and the deploy fails.
- Network security perimeters (`AddPulumiNetworkSecurityPerimeter`, `WithAccessRule`, `WithNetworkSecurityPerimeter`). Access rules take `AddressPrefixes`, `Subscriptions`, `FullyQualifiedDomainNames` and inbound `ServiceTags`:

  ```csharp
  var rg = builder.AddPulumiAzureResourceGroup("shared");
  builder.AddPulumiNetworkSecurityPerimeter("nsp", rg)
      .WithAccessRule(new AzureNspAccessRule
      {
          Name = "allow-azure-monitor",
          Direction = NetworkSecurityPerimeterAccessRuleDirection.Inbound,
          ServiceTags = { AzureServiceTags.AzureMonitor }
      });
  ```

  On a perimeter taken with `AsExisting`, the deployment makes a profile of its own for its access rules and associations, and leaves the perimeter's profiles alone. A stack that 5.0.0 or earlier gave a `defaultProfile` on such a perimeter moves to the new profile on its next deploy; to keep the old one, call `.ConfigureInfrastructure(infra => infra.Profile.Set("profileName", "defaultProfile"))`.

  Service tags are supported for perimeter-associated Key Vault, Azure Monitor, AI Search, Event Hubs and Service Bus, not Storage.

`aspire destroy` can fail once with `CannotDeleteResource` on a private DNS zone, right after the zone's network link is deleted. Run it again.

## Private endpoint targets

`AddPrivateEndpoint` takes:

- Storage: what `AddBlobs`, `AddQueues`, `AddTables` or `AddDataLake` returns;
- Key Vault, Cosmos DB, Service Bus (which becomes Premium) and Event Hubs;
- Azure SQL server, which also adds what its database users need (see the [SQL README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Sql#private-endpoint));
- PostgreSQL flexible server, Managed Redis, AI Search, Azure OpenAI and App Configuration;
- SignalR, Web PubSub (both become `Standard_S1` unless `Sku` is set) and Container Registry (which becomes Premium);
- Foundry, API Management and a Container Apps environment;
- anything else through `AddPulumiPrivateLinkTarget`.

For all of these but API Management and a private link target, the resource's public network access is turned
off (Storage, Key Vault, Cosmos DB, Service Bus and Event Hubs stay `SecuredByPerimeter` with an enforced perimeter), so it can only be reached from the virtual network: apps,
Functions host storage (which uses blobs, queues and tables) and anything else outside it lose access. That goes for the whole storage account, also for the services without an endpoint. API Management keeps
public access until `WithPublicNetworkAccess(false)`, and a private link target is not changed. Data Lake clients usually
need the blob endpoint too. If you later remove every endpoint, check that public access is back on, and the SKU if it was raised for the endpoint (Azure may refuse to lower it while the endpoint still exists). Network security perimeters support only some of these services; see Microsoft's list before associating one.
An existing resource is not changed. Azure Cache for Redis has no built-in target.

A private link target takes the id of a resource as a string: a literal ARM id, or for a resource of the same stack
its Pulumi id:

```csharp
var target = builder.AddPulumiPrivateLinkTarget("queue-link",
    ((IPulumiAzureResourceWithId)storage.Resource).IdExpression,   // Sheridan.Aspire.Pulumi.Azure.Base
    "queue", "privatelink.queue.core.windows.net");
peSubnet.AddPrivateEndpoint(target);
```

`aspire destroy` can fail on a private DNS zone with `CannotDeleteResource` ("nested resources exist"), although its virtual network link was just deleted: Azure takes a moment to notice. Run `aspire destroy` again.

### One resource with endpoints in two networks

Endpoints of one resource all register the same record, so when two networks with an endpoint for it share the zone, only one
address resolves. Publishing warns about it. There are two ways to fix that:

- **Peered networks**: keep one endpoint, and link its zone to the other network with `GetOrCreatePrivateDnsZone`.
- **Separate networks**: give the one added last zones of its own, before its endpoints:

```csharp
var vnet2 = builder.AddPulumiVirtualNetwork("vnet2", rg2, "10.1.0.0/16").WithOwnPrivateDnsZones();
pe1.AddPrivateEndpoint(storage);   // pe1 is a subnet of another network, linked to the shared zone
vnet2.AddSubnet("pe2", "10.1.1.0/24").AddPrivateEndpoint(storage);
```

All private endpoints of `vnet2` then register in its zones (Aspire name `<zone name>-<network>`, dots as dashes), and it doesn't
resolve resources that only have an endpoint in another network. `GetOrCreatePrivateDnsZone(name, vnet2.Resource)` returns its
zone. Azure allows one zone of a name in a resource group. The zones go in the network's group, so if that has the shared ones, pass
another: `WithOwnPrivateDnsZones(dnsGroup)`. Publishing fails when two have the same group.

**On a deployed network** the next deploy creates its zones and replaces its links (deleting them first, so names don't resolve from it
for a moment) and its endpoints' DNS zone groups. Choose a network that isn't the first one linked to the shared zones, as those are in
the first one's resource group. Removing the old DNS zone group can remove the record from the shared zone too: check that it is still there,
and if not, delete the first endpoint's DNS zone group (`default`) in Azure and create it again with `aspire deploy` after `pulumi refresh`. To **undo** it, first delete in Azure
the network's links to its own zones and its endpoints' `default` DNS zone groups.

## Associating resources with a perimeter

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var nsp = builder.AddPulumiNetworkSecurityPerimeter("nsp", rg)
    .WithAccessRule(new AzureNspAccessRule
    {
        Name = "allow-my-subscription",
        Direction = NetworkSecurityPerimeterAccessRuleDirection.Inbound,
        Subscriptions = { "00000000-0000-0000-0000-000000000000" }
    });

// publicNetworkAccess: SecuredByPerimeter
builder.AddPulumiAzureKeyVault("kv", rg).WithNetworkSecurityPerimeter(nsp);

// Learning mode keeps the service's default public network access
builder.AddPulumiStorage("storage", rg)
    .WithNetworkSecurityPerimeter(nsp, NetworkSecurityPerimeterAssociationAccessMode.Learning);
```

`WithNetworkSecurityPerimeter` accepts Key Vault, Storage, Cosmos DB, Event Hubs, Service Bus and SQL Server resources (and any other `IPulumiAzureResourceWithId`, such as Foundry or a `AddPulumiPrivateLinkTarget` wrapper). The perimeter and the resource must be bound to the same Pulumi stack.

In **Enforced** mode (the default) those six services are also deployed with `publicNetworkAccess: SecuredByPerimeter`, as in the official integration, so they are not publicly reachable before the association deploys or if it is removed:

- Only the perimeter's access rules then allow public traffic, so add inbound rules for whatever must reach the resource (your apps, and for SQL the deployment script that creates database users, which runs after the association and fails the deployment if it cannot connect). The script has no predictable IP address, so use a `Subscriptions` rule for the deploying subscription rather than `AddressPrefixes`.
- **Learning** mode and existing resources (`AsExisting` / `PublishAsExisting`) are not modified. Wrapping a resource in `AddPulumiPrivateLinkTarget` does not modify it either; pass the resource itself.
- To use a different value, set it with `ConfigureInfrastructure`, for example `kv.ConfigureInfrastructure(i => i.KeyVaultService.Set("properties.publicNetworkAccess", "Enabled"))` or `storage.ConfigureInfrastructure(i => i.StorageAccount.Set("publicNetworkAccess", "Enabled"))`.

## Notes

- Edit generated resources with `ConfigureInfrastructure`; see the [network overlay notes](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/reference/overlays/network/).

## Existing resources

Virtual networks, network security groups, public IP addresses, NAT gateways and network security perimeters take `AsExisting` / `PublishAsExisting`. Subnets and security rules that you declare on them are still created; public IP addresses can't be added to an existing NAT gateway. Set `WithLocation` on private endpoints in a virtual network of another region than the stack's.

```csharp
var vnet = builder.AddPulumiVirtualNetwork("vnet", rg)
    .AsExisting("shared-vnet", "shared-rg");
```

```csharp
vnet.AddSubnet("apps", "10.0.4.0/24");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.Network`](https://www.nuget.org/packages/Aspire.Hosting.Azure.Network) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
