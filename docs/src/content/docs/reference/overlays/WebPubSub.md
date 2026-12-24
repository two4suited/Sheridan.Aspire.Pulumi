---
title: "Azure.Provisioning.WebPubSub overlay (issue #51)"
---

Pulumi port of `Aspire.Hosting.Azure.Provisioning.WebPubSub`. The overlay lets you customize the Web PubSub resources emitted for
`AddPulumiWebPubSub` before the Pulumi program is written. See [provisioning.md](/Sheridan.Aspire.Pulumi/concepts/provisioning/) for the shared
`ConfigureInfrastructure` machinery.

**Packaging decision:** the overlay lives alongside the hosting project (`Sheridan.Aspire.Pulumi.Azure.WebPubSub`), not in a
sibling opt-in package. It was added together with the hosting port (`PulumiWebPubSubInfrastructure.cs`); this issue only documents it.

## Roots

| Upstream root | Pulumi property | Resource |
| --- | --- | --- |
| `WebPubSubService` | `infra.WebPubSubService` (on the service builder) | `azure-native:webpubsub:WebPubSub` |
| `WebPubSubHub` | `infra.Hub` (on the hub builder returned by `AddHub`) | `azure-native:webpubsub:WebPubSubHub` |

As upstream, each hub is customized through its own builder. `infra.Hubs` on the service overlay still returns the hub nodes
but is obsolete. Other resources are reachable with `GetResource(id)` / `GetResources(type)`. A hub callback runs as soon as
its hub is added; the service callback runs last, after all hubs and role assignments. A handler URL that reads an output of
the same stack (such as Front Door's `GetEndpointUrl`) is filled in after both.

For an existing Web PubSub service (`AsExisting` / `PublishAsExisting`) it is not created, so `WebPubSubService` throws `InvalidOperationException`; `infra.Hub` on a hub builder and `GetResource(id)` still work.

## Example

Property paths are azure-native `webpubsub:WebPubSub` input names (verified with `pulumi package get-schema azure-native`;
inputs include `tls`, `networkACLs`, `liveTraceConfiguration`, `publicNetworkAccess`, `sku`, `socketIO`):

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var pubsub = builder.AddPulumiWebPubSub("pubsub", rg)
    .WithPulumiStack(azureStack)
    .ConfigureInfrastructure(infra =>
    {
        infra.WebPubSubService.Set("tls.clientCertEnabled", false);
        infra.WebPubSubService.Set("publicNetworkAccess", "Disabled");
    });

pubsub.AddHub("chat")
    .ConfigureInfrastructure(infra => infra.Hub.Set("properties.anonymousConnectPolicy", "allow"));
```

For example, `Set("tls.clientCertEnabled", false)`; `aspire publish` emits `tls: { clientCertEnabled: false }` under the
service's `properties` in `Pulumi.yaml`. Hub settings live under the hub's `properties` input (`WebPubSubHubProperties`).

## Unsupported / excluded

- **Compile-time types:** the generated `Pulumi.AzureNative.WebPubSub` classes cannot be used with the YAML pipeline, so
  `WebPubSubService` is a property bag addressed by schema names. Typos surface at `pulumi up`.
- **Polyglot (ATS) projection:** no Pulumi equivalent; the callback is C#-only.
- **Experimental opt-in gate:** `ASPIREAZUREPROVISIONING001` is not replicated.
- **`BicepValue<T>` operators:** see provisioning.md; use `PulumiExpr` and `${res.prop}` references.
