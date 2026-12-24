# Sheridan.Aspire.Pulumi.Azure.OperationalInsights

Log Analytics workspaces provisioned by Pulumi, a drop-in for `AddAzureLogAnalyticsWorkspace`.

`AddPulumiLogAnalyticsWorkspace` provisions a workspace you can share between Container Apps environments, App Insights and Kubernetes.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.OperationalInsights
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var law = builder.AddPulumiLogAnalyticsWorkspace("logs", rg)
    .WithLocation("westeurope");

var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg)
    .WithAzureLogAnalyticsWorkspace(law);

builder.Build().Run();
```

## Features

- The workspace is hidden from the dashboard in [run mode](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi#readme).
- `WithLocation`, `WithPulumiStack` and `WithResourceGroup` come from `Sheridan.Aspire.Pulumi.Azure.Base`.
- Use `ConfigureInfrastructure` to adjust the workspace, for example retention or SKU.

## Existing resources

`AsExisting` / `PublishAsExisting` look the workspace up; environments and components linked to it use it.

```csharp
builder.AddPulumiLogAnalyticsWorkspace("logs", rg)
    .AsExisting("shared-logs", "shared-rg");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.OperationalInsights`](https://www.nuget.org/packages/Aspire.Hosting.Azure.OperationalInsights) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
