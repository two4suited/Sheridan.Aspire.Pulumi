---
title: Existing resources
description: Use a resource that already exists when publishing (AsExisting) or when running locally (RunAsExisting).
sidebar:
  order: 5
---

As in the official Aspire integrations, a resource can stand for one that already exists. An existing resource is looked
up, and never changed or deleted.

| Call | Applies to |
| --- | --- |
| `PublishAsExisting(name, resourceGroup?)` | `aspire publish` / `aspire deploy` |
| `AsExisting(name, resourceGroup?)` | the same call: unlike the official one it does not change `aspire run` |
| `RunAsExisting(name, resourceGroup?)` | `aspire run` |

```csharp
var rg = builder.AddPulumiAzureResourceGroup("app");

var vault = builder.AddPulumiAzureKeyVault("kv", rg)
    .PublishAsExisting("shared-vault", "platform-rg")
    .RunAsExisting("shared-vault");
```

The resource group is the one that holds the existing resource. When you leave it out, the group given to `AddPulumiX`
is used, and it has to be `AsExisting` itself. When a call is repeated, the last one counts.

:::caution
Use `AsExisting` for a resource that this stack did not create. If the stack created it, the call takes it out of the
generated program, and Pulumi deletes what is no longer there. Remove it from the stack's state first, with
`pulumi state delete <urn>`.
:::

## Parameters

Every one of these calls also takes parameters, so each environment can name its own resource:

```csharp
var vaultName = builder.AddParameter("vault-name");
var vaultGroup = builder.AddParameter("vault-rg");
builder.AddPulumiAzureKeyVault("kv", rg).AsExisting(vaultName, vaultGroup);
```

The generated program reads a parameter from the stack config entry named after it (`vaultName`, `vaultRg`). The
parameter's value is the default of that entry, so a value set on the stack or in its ESC environment wins. A parameter
without a value has to be set there.

A secret parameter that has a value is different: it is passed as secret config and not written to `Pulumi.yaml`, and a
stack config value under the parameter's key does not override it. Change the parameter's value instead.
A resource group can be named by a parameter too: `AddPulumiAzureResourceGroup("platform").AsExisting(groupName)`.

`AsExistingInResourceGroup`, `AsExistingInSubscription` and `AsExistingInTenant` are not available, and neither is any of
these calls on an App Service environment.

## What an existing resource still gets

Settings of the resource itself (SKU, region, network settings) are not applied, and its `ConfigureInfrastructure` root
throws. Child resources you declare on it, and role assignments, are still created:

| Resource | Still created | Skipped besides the resource |
| --- | --- | --- |
| Cosmos DB | databases, containers, role assignments, Key Vault and secrets for access key authentication | |
| PostgreSQL | databases, Entra administrators, Key Vault and secrets for password authentication | the firewall rule; the default login `pgadmin`, so pass the server's login |
| Azure OpenAI | model deployments, role assignments | |
| AI Search | role assignments | |
| Data Explorer | databases and their scripts, role assignments | |
| Application Insights, Log Analytics | nothing | the workspace Application Insights would otherwise create or link |
| Front Door | endpoints, origin groups, origins and routes for your origins | the profile, which has to be Premium for Private Link origins |
| Virtual network | subnets you declare | |
| Network security group | security rules you declare | |
| NAT gateway | nothing | public IP addresses, which can't be added to it |
| Network security perimeter | its profile `defaultProfile`, access rules and associations. The deploy fails when the perimeter already has a profile of that name | |

The package READMEs describe the other resources. Declare only the child resources that the deployment should own:
`aspire destroy` deletes those, and leaves the existing resource and everything else in it.

## RunAsExisting

`RunAsExisting` builds the connection string from the name, so nothing has to be generated or deployed first. The app
signs in with your Azure credentials, which need their own roles on the resource: the role assignments that publishing
creates are for the deployed app. It has no effect when publishing. It can't be combined with `RunAsEmulator` or
`RunAsContainer` on the same resource.

| Resource | Connection string |
| --- | --- |
| Key Vault | `https://<name>.vault.azure.net/` |
| Storage | the blob, queue, table and Data Lake endpoints of `<name>` |
| Service Bus, Event Hubs | `<name>.servicebus.windows.net` |
| Cosmos DB | `https://<name>.documents.azure.com:443/` |
| SQL | `<name>.database.windows.net` |
| PostgreSQL (Entra authentication) | `Host=<name>.postgres.database.azure.com` |
| Azure Cache for Redis (Entra authentication) | `<name>.redis.cache.windows.net` |
| App Configuration | `https://<name>.azconfig.io` |
| AI Search | `https://<name>.search.windows.net` |
| SignalR | `https://<name>.service.signalr.net` |
| Web PubSub | `https://<name>.webpubsub.azure.com` |

Outside the Azure public cloud, pass the host name or URL instead of the name. A parameter holds the name, and is only
for the public cloud (Storage and Service Bus: see their READMEs).

It is not available where the name alone does not give the connection string:

- Azure Managed Redis and Data Explorer, whose host names include the region;
- Azure OpenAI and Foundry, whose endpoint uses a custom subdomain that can differ from the name;
- Application Insights, whose connection string holds an instrumentation key;
- Cosmos DB and Redis with access key authentication, and PostgreSQL with password authentication, whose connection
  string is a Key Vault secret.

Call `WithAccessKeyAuthentication` or `WithPasswordAuthentication` before `RunAsExisting`, so that the combination is
rejected.
