---
title: "PrivateDns overlay (issue #43)"
---

Port of `Aspire.Hosting.Azure.Provisioning.PrivateDns`. Packaging decision: **lives alongside the hosting project**
(`Sheridan.Aspire.Pulumi.Azure.Network`); there is no sibling `...PrivateDns.Provisioning` package. See [the provisioning guide](/Sheridan.Aspire.Pulumi/concepts/provisioning/).

## Roots

`ConfigureInfrastructure` on `IResourceBuilder<PulumiPrivateDnsZoneResource>` hands you a `PulumiPrivateDnsInfrastructure`:

| Upstream root | Here | Pulumi type |
|---|---|---|
| `PrivateDnsZone` | `infra.PrivateDnsZone` | `azure-native:privatedns:PrivateZone` |
| (extra) | `infra.VirtualNetworkLink` | `azure-native:privatedns:VirtualNetworkLink` |
| (extra) | `infra.VirtualNetworkLinks` | the links to every virtual network of the zone |

There is one zone per private link zone name and stack. Private endpoints for the same service in several virtual networks share it, and it gets a
link for each network; `VirtualNetworkLink` is the first one. Each link's id is `<zone><network>VnetLink`, so you can reorder networks. Up to 3.9.2 the first network's link was
`<zone>VnetLink`: a Pulumi alias renames it without replacing it. Code of yours that names a link by id (`GetResource`, `DependsOn`) has to use the new one, or better
`infra.VirtualNetworkLink` / `VirtualNetworkLinks`. Don't change which network comes first in the same deploy
that upgrades from 3.9.2 or earlier, or the deploy fails.

## One resource with endpoints in two networks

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
zone, also for `ConfigureInfrastructure`. Azure allows one zone of a name in a resource group. The zones go in the network's group, so if that has the shared ones, pass
another: `WithOwnPrivateDnsZones(dnsGroup)`. Publishing fails when two have the same group.

**On a deployed network** the next deploy creates its zones and replaces its links (deleting them first, so names don't resolve from it
for a moment) and its endpoints' DNS zone groups. Choose a network that isn't the first one linked to the shared zones, as those are in
the first one's resource group. Removing the old DNS zone group can remove the record from the shared zone too: check that it is still there,
and if not, delete the first endpoint's DNS zone group (`default`) in Azure and create it again with `aspire deploy` after `pulumi refresh`. To **undo** it, first delete in Azure
the network's links to its own zones and its endpoints' `default` DNS zone groups.

The callback runs last in the zone's `ContributeResourcesAsync`. Other network resources (subnets, NSGs, ...) belong to their own
resources and are reachable by id via `infra.GetResource(id)` only when they are in the same program.

## Example

Paths are azure-native input properties (`privatedns:PrivateZone`, `privatedns:VirtualNetworkLink`):

```csharp
builder.GetOrCreatePrivateDnsZone("privatelink.blob.core.windows.net", vnet.Resource)
    .WithPulumiStack(stack)
    .ConfigureInfrastructure(infra =>
    {
        infra.PrivateDnsZone.Set("tags.team", "platform");
        infra.VirtualNetworkLink.Set("registrationEnabled", true);
        infra.VirtualNetworkLink.Set("resolutionPolicy", "NxDomainRedirect");
    });
```

Verified with `aspire publish`: `team: "platform"` appears in the zone tags in `Pulumi.yaml`. Zones created implicitly by
`WithPrivateEndpoint` are reachable by looking them up with `GetOrCreatePrivateDnsZone` and calling `ConfigureInfrastructure` on the result.

## Not supported (and why)

- Compile-time types (`PrivateDnsZone`, `PrivateDnsARecord`, ...): the pipeline emits Pulumi YAML, so azure-native's .NET args classes cannot be
  used. Record sets are added with `infra.AddResource(id, "azure-native:privatedns:PrivateRecordSet")` and `Set(...)`.
- Polyglot (ATS) projection: no Pulumi equivalent; the callback is C#-only.
- The experimental opt-in gate (`ASPIREAZUREPROVISIONING001`): not replicated.
- `BicepValue<T>` operators/ternaries: use `PulumiExpr` or `${res.prop}` strings.
