# Sheridan.Aspire.Pulumi.Azure.Kusto

Azure Data Explorer (Kusto) clusters provisioned by Pulumi, a drop-in for `AddAzureKustoCluster`.

`AddPulumiKustoCluster` provisions a cluster with the official defaults (`Standard_E2a_v4`, Standard tier, capacity 2) and `AddReadWriteDatabase` adds databases to it.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.Kusto
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var kusto = builder.AddPulumiKustoCluster("kusto", rg);
var telemetry = kusto.AddReadWriteDatabase("telemetry")
    .WithCreationScript(".create table T (A:string)");

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithReference(telemetry);   // ConnectionStrings__telemetry

builder.Build().Run();
```

## Features

- The cluster connection string is `Data Source=<clusterUri>`; a database adds `;Initial Catalog=<db>`.
- Compute environments hosting a referencing app get the database `User` principal role on every database.
- `WithSku(name, tier, capacity)` is a Pulumi addition; `WithCreationScript` provisions an `azure-native:kusto:Script`.
- Aliases: `AddPulumiAzureKustoCluster`, `AddPulumiKusto`.

## Notes

- Not ported: `RunAsEmulator` / `WithHostPort`, Kusto Explorer dashboard commands and health checks.

## Existing resources

`AsExisting` / `PublishAsExisting` look the cluster up; databases, scripts and role assignments are still created, in the cluster's region. There is no `RunAsExisting`: the host name includes the region.

```csharp
builder.AddPulumiKusto("kusto", rg)
    .AsExisting("sharedkusto", "shared-rg");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.Kusto`](https://www.nuget.org/packages/Aspire.Hosting.Azure.Kusto) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
