# Sheridan.Aspire.Pulumi.Azure.AppConfiguration

Azure App Configuration provisioned by Pulumi, a drop-in for `AddAzureAppConfiguration`.

`AddPulumiAppConfiguration` provisions a standard-SKU configuration store with local auth disabled. The endpoint is the connection string, so `WithReference(appConfig)` yields `ConnectionStrings__appconfig`.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.AppConfiguration
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var appConfig = builder.AddPulumiAppConfiguration("appconfig", rg)
    .RunAsEmulator();   // local emulator container (run mode only)

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithRoleAssignments(appConfig, AzureAppConfigurationRole.AppConfigurationDataReader)   // default is Data Owner; applies with or without WithReference
    .WithReference(appConfig);

builder.Build().Run();
```

## Features

- Outputs: `appConfigEndpoint`, `name`, `id`.
- Emulator options: `WithDataVolume` or `WithDataBindMount` (use one, not both: Aspire 17 throws when both target the same path), `WithHostPort`, `WithAnonymousAccess`.
- With `RunAsEmulator` the store shows the state of the emulator (`Running`, or `FailedToStart` when it fails or stops), and everything that references the store waits for it.
- `PublishAsExisting` / `AsExisting`, and `ConfigureInfrastructure` on the `AppConfigurationStore` root. Alias: `AddPulumiAzureAppConfiguration`. A null resource group means the group given when the resource was added, which then has to be `AsExisting`; otherwise generating the program fails.

## Notes

- Not ported: the polyglot (ATS) projections.

## Existing resources

`AsExisting` / `PublishAsExisting` use it when publishing. `RunAsExisting` uses the deployed one under `aspire run`.

```csharp
builder.AddPulumiAppConfiguration("config", rg)
    .PublishAsExisting("shared-config", "shared-rg")
    .RunAsExisting("shared-config");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.AppConfiguration`](https://www.nuget.org/packages/Aspire.Hosting.Azure.AppConfiguration) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Private endpoint

A private endpoint turns public network access off. See [private endpoint targets](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#private-endpoint-targets).

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var subnet = builder.AddPulumiVirtualNetwork("vnet", rg).AddSubnet("endpoints", "10.0.2.0/24");
var config = builder.AddPulumiAppConfiguration("config", rg);
subnet.AddPrivateEndpoint(config);
```
