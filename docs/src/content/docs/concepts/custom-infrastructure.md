---
title: Any other Azure resource
description: AddPulumiInfrastructure and GetOutput provision Azure resources that have no integration package.
sidebar:
  order: 5
---

`AddPulumiInfrastructure` adds any Azure resource that has no package of its own, without writing a class. It is the Pulumi
counterpart of Aspire's `AddAzureInfrastructure`. It is in `Sheridan.Aspire.Pulumi.Azure.Base`, which every Azure resource package
already references.

```csharp
using Sheridan.Aspire.Pulumi.Azure.AppContainers; // AddPulumiAzureContainerAppEnvironment
using Sheridan.Aspire.Pulumi.Azure.Base;          // AddPulumiInfrastructure, AddPulumiAzureResourceGroup
using Sheridan.Aspire.Pulumi.Provisioning;        // PulumiExpr

var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");
var rg = builder.AddPulumiAzureResourceGroup("shared");
builder.AddPulumiAzureContainerAppEnvironment("env", rg); // where the apps are deployed

var maps = builder.AddPulumiInfrastructure("maps", rg, infra =>
{
    var account = $"{infra.AspireResource.Id}Account";
    infra.AddResourceInGroup(account, "azure-native:maps:Account")
        .Set("accountName", infra.NameFor(AzureNameKind.CognitiveServicesAccount))
        .Set("kind", "Gen2")
        .Set("sku.name", "G2");
    infra.AddOutput("clientId", PulumiExpr.Ref(account, "properties.uniqueId"));
});

var api = builder.AddDotnetProject("api", "../Api/Api.csproj");

// 'aspire run' does not read a deployed stack's outputs.
if (builder.ExecutionContext.IsPublishMode)
    api.WithEnvironment("MAPS_CLIENT_ID", maps.GetOutput("clientId"));

builder.Build().Run();
```

The callback runs when the stack's program is generated (`aspire publish` / `aspire deploy`), not while the AppHost is built.
It runs more than once: a deployment generates the program again after provisioning, and a stack that is linked to another
is generated along with it. It must add the same things each time and have no side effects (no random names, no counters,
nothing created outside the program). The same goes for `ConfigureInfrastructure` callbacks.

## Adding resources

Resource types and property names are those of the [azure-native provider](https://www.pulumi.com/registry/packages/azure-native/).
A wrong name is only reported by `pulumi preview` / `pulumi up`.

A type is the full token, `package:module:Type`, as Pulumi records it in the state. A resource of another provider needs
the long form, such as `random:index/randomPassword:RandomPassword`: a deployment targets resources by their recorded
type, so a short form does not work. A two-part token such as `random:RandomPassword` fails generation. Do not write
`random:index:RandomPassword` either, which is not rejected.

| Method | Sets |
| --- | --- |
| `AddResourceInGroup(id, type)` | `resourceGroupName`, `location` and the `aspire-resource-name` tag |
| `AddResourceInGroup(id, type, regional: false)` | `resourceGroupName`, for child resources |
| `AddResource(id, type)` | nothing, for resources such as role assignments |

Each returns the resource: set properties with `Set("a.b", value)` (null removes one), and options with `SetOption` and
`DependsOn`. `infra.Program` gives access to the whole program, for example to look up an existing resource with a variable
or to call `AddRoleAssignment`. No role is assigned to your apps automatically.

The `id` is the resource's name in the Pulumi program, which all resources of the stack share, those of other Aspire
resources included. A second resource with the same id fails, and the error names both Aspire resources. Start ids with
`infra.AspireResource.Id`, as above, so that one callback can serve several resources:

```csharp
void Maps(PulumiAzureResourceInfrastructure infra)
{
    var account = $"{infra.AspireResource.Id}Account";
    // ... as above
}

builder.AddPulumiInfrastructure("maps", rg, Maps);
builder.AddPulumiInfrastructure("eu-maps", rg, Maps).WithLocation("westeurope"); // euMapsAccount
```

### Renaming a resource

Changing an id (or the Aspire name it is made from) replaces the Azure resource. When the Azure name stays the same, as
with `infra.NameFor` while the Aspire name is unchanged or with `WithAzureName`, the replacement conflicts with the old
resource. Say what the resource was called instead:

```csharp
infra.AddResourceInGroup($"{infra.AspireResource.Id}Account", "azure-native:maps:Account")
    .RenamedFrom("account");
```

`RenamedFrom` adds the `aliases` option with exactly this string, `$` signs included (Pulumi fills in the stack and project):

```text
urn:pulumi:${pulumi.stack}::${pulumi.project}::<type>::<oldId>
```

If you write the option with `SetOption`, use that form (or the one with a parent type, below). The pipeline renames only by these in the
state before its targeted update. With another form, an update can leave the resource in the state twice.

A resource with a `parent` option has the parent's type in its URN, so `RenamedFrom` throws for it, whether `parent` is set
before or after. Set `aliases` yourself, with the URN that the resource had. For a resource that already had the parent:

```text
urn:pulumi:${pulumi.stack}::${pulumi.project}::<parent type>$<type>::<oldId>
```

### Changing the Aspire name

`infra.NameFor` composes the Azure name from the Aspire name, so renaming the Aspire resource (`maps` to `geo`) also
composes a new Azure name, which replaces the Azure resource even with `RenamedFrom`. Pin the old Azure name with
`WithAzureName`:

```csharp
builder.AddPulumiInfrastructure("geo", rg, Geo) // Geo uses the id geoAccount, with .RenamedFrom("mapsAccount")
    .WithAzureName(AzureNameKind.CognitiveServicesAccount, "my-app-maps-dev"); // the name it has in Azure
```

The pinned name applies to every stack that the AppHost deploys, so pin it per environment when the names differ.
The stack outputs are renamed too, from `maps_clientId` to `geo_clientId`.

## Aspire parameters

`infra.AddParameter(parameter)` returns the value of a parameter, to set as a property:

```csharp
var sku = builder.AddParameter("maps-sku");

builder.AddPulumiInfrastructure("maps", rg, infra =>
    infra.AddResourceInGroup($"{infra.AspireResource.Id}Account", "azure-native:maps:Account")
        .Set("accountName", infra.NameFor(AzureNameKind.CognitiveServicesAccount))
        .Set("kind", "Gen2")
        .Set("sku.name", infra.AddParameter(sku)));
```

A secret parameter's value is stored as encrypted stack config and not written to `Pulumi.yaml`. A parameter without a
value becomes a config entry named after it (`mapsSku`), which you set on the stack. Do not pass the parameter itself to `Set`.

## Names, location, group and stack

The resource has what every other Azure resource has:

- `WithLocation("westeurope")` changes `infra.Location`, which otherwise is the stack's `location` config value.
- `infra.NameFor(kind, suffix)` composes a name as described in [naming](../naming/), and `WithAzureName(kind, name, suffix)`
  pins it. Pick the `AzureNameKind` whose rules fit the resource, or write the name yourself. Without a name property,
  Pulumi names the Azure resource.
- The resource group is the second argument, new or [existing](../resource-groups/). `infra.ResourceGroupName` is its name.
- `WithPulumiStack(stack)` binds it to a stack when there are several.
- `ConfigureInfrastructure` callbacks run after the callback given to `AddPulumiInfrastructure`, and get the same
  `PulumiAzureResourceInfrastructure`.

## Outputs

`infra.AddOutput(name, value)` declares an output, and `GetOutput(name)` reads it. Names are letters, digits and
underscores. In the Pulumi stack the output is called `{resource id}_{name}`, for example `maps_clientId`.
`AddOutput(name, value, secret: true)` has Pulumi store it encrypted.

- Declaring an output twice fails. To change one in `ConfigureInfrastructure`, set
  `infra.Program.Outputs["{resource id}_{name}"]`.
- Asking for an output that isn't declared fails `aspire publish` / `aspire deploy`.
- An app gets the value from the deploy pass, once the resources exist. The published `Pulumi.yaml` does not hold the variable.
  An app of another stack can read it too: its stack is then deployed after this one.
- Another `AddPulumiInfrastructure` in the same stack can use it as a property value, e.g.
  `.Set("properties.someId", maps.GetOutput("clientId"))`. Another stack's program cannot.
- `aspire run` does not read a deployed stack's outputs, so pass them only in publish mode, as in the sample above.
