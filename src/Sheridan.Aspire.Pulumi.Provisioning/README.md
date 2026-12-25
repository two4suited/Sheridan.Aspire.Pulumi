# Sheridan.Aspire.Pulumi.Provisioning

Customize the Pulumi resources an integration generates with `ConfigureInfrastructure`, the Pulumi counterpart of Azure.Provisioning.

Official Aspire integrations let you edit the generated Bicep through typed `Azure.Provisioning` models. This package provides the equivalent for Pulumi: a `PulumiInfrastructure` object handed to your callback, from which you set any azure-native property by its schema path.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Provisioning
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var search = builder.AddPulumiSearch("search", rg)   // Sheridan.Aspire.Pulumi.Azure.Search
    .ConfigureInfrastructure(infra =>
    {
        infra.SearchService.Set("replicaCount", 3);
        infra.SearchService.Set("properties.publicNetworkAccess", "Disabled");
    });

builder.Build().Run();
```

## Features

- `PulumiInfrastructure` exposes the resources a contributor added (`Resources`, `GetResource(id)`, `TryGetResource(id)`, lookup by type token).
- `PulumiResourceBuilder` / `PulumiResourceNode` set properties by dotted azure-native schema names (for example `properties.sku.name`).
- `PulumiExpr` builds Pulumi expressions (`${resource.output}`, `fn::` functions) for values that depend on other resources.
- Callbacks run last in each resource's contribution, so they see (and can override) everything the integration generated.
- Callbacks run every time the program is generated, more than once in a deployment: keep them repeatable and free of side effects.
- `node.RenamedFrom(oldId)` keeps the Azure resource when you change its program id, by adding the alias the pipeline renames by. It throws on a resource with a `parent` option; set `aliases` to the old URN, parent type included, there.

## Notes

- Properties are untyped dotted paths: a typo surfaces at `pulumi preview` / `pulumi up`, not at compile time. Check names with `pulumi package get-schema azure-native`.
- Integration packages already reference this package; you only add it yourself to write your own integrations.

Values can also be `PulumiOutputReference`s of resources in the same stack, e.g. `node.Set("properties.vaultUri", kv.Resource.VaultUri)`, which is written as the `${...}` expression behind that output. Pulumi YAML cannot read another stack's outputs, so a cross-stack reference fails when the program is generated; so does passing a reference to `PulumiExpr.Interpolate` (use `PulumiExpr.Ref`) or assigning another Aspire value such as an endpoint reference.

## Learn more

- Adding Azure resources that have no package: [`AddPulumiInfrastructure`](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/custom-infrastructure/) (in `Sheridan.Aspire.Pulumi.Azure.Base`).
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
