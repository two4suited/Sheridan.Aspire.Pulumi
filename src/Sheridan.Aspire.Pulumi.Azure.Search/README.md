# Sheridan.Aspire.Pulumi.Azure.Search

Azure AI Search provisioned by Pulumi, a drop-in for `AddAzureSearch`.

`AddPulumiSearch` provisions a search service matching the official Bicep: `basic` SKU, 1 partition, 1 replica and local (key) auth disabled. The connection string is `Endpoint=<endpoint>`.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.Search
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var search = builder.AddPulumiSearch("search", rg)
    .WithSku("standard")   // Pulumi addition
    .ConfigureInfrastructure(infra => infra.SearchService.Set("replicaCount", 3));

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithReference(search);

builder.Build().Run();
```

## Features

- Outputs: `Endpoint`, `Name`, `Id`.
- `WithReference(search)` grants the compute environment's identity *Search Index Data Contributor* and *Search Service Contributor*; `WithRoleAssignments(search, AzureSearchRole....)` replaces them. Roles given with `WithRoleAssignments` apply with or without `WithReference`.
- `WithReference(search)` also sets the connection properties of the official integration: `SEARCH_URI` for a resource named `search`.
- Alias: `AddPulumiAzureSearch`.

## Notes

- Not ported: a local emulator (the official integration has none).

## Existing resources

`AsExisting` / `PublishAsExisting` look the service up; role assignments are still created. `RunAsExisting` uses the deployed one under `aspire run`.

```csharp
builder.AddPulumiSearch("search", rg)
    .PublishAsExisting("shared-search", "shared-rg")
    .RunAsExisting("shared-search");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.Search`](https://www.nuget.org/packages/Aspire.Hosting.Azure.Search) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Private endpoint

A private endpoint turns public network access off. The free tier has none. See [private endpoint targets](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#private-endpoint-targets).

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var subnet = builder.AddPulumiVirtualNetwork("vnet", rg).AddSubnet("endpoints", "10.0.2.0/24");
var search = builder.AddPulumiSearch("search", rg);
subnet.AddPrivateEndpoint(search);
```
