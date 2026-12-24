# Sheridan.Aspire.Pulumi.Azure.ApplicationInsights

Application Insights provisioned by Pulumi, a drop-in for `AddAzureApplicationInsights`.

`AddPulumiApplicationInsights` provisions a `web` Application Insights component backed by a Log Analytics workspace. Without a workspace, a PerGB2018 workspace is created in the same resource group, as the official Bicep does.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.ApplicationInsights
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var logs = builder.AddPulumiLogAnalyticsWorkspace("logs", rg);   // Sheridan.Aspire.Pulumi.Azure.OperationalInsights
var insights = builder.AddPulumiApplicationInsights("appinsights", rg)
    .WithLogAnalyticsWorkspace(logs);

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithReference(insights);   // APPLICATIONINSIGHTS_CONNECTION_STRING

builder.Build().Run();
```

## Features

- Application Insights is hidden from the dashboard in [run mode](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi#readme).
- Outputs: `appInsightsConnectionString`, `name`, `id`. `WithReference` injects the connection string as `APPLICATIONINSIGHTS_CONNECTION_STRING`, as the official integration does.
- Up to 3.9.3 it was `ConnectionStrings__<name>`: code that reads `Configuration.GetConnectionString("<name>")` has to read `APPLICATIONINSIGHTS_CONNECTION_STRING` instead.
- `WithLogAnalyticsWorkspace(law)` links an existing workspace bound to the same stack.

## Existing resources

`AsExisting` / `PublishAsExisting` look the component up for its connection string. Nothing else is created, and `WithLogAnalyticsWorkspace` has no effect on it.

```csharp
builder.AddPulumiApplicationInsights("insights", rg)
    .AsExisting("shared-insights", "shared-rg");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.ApplicationInsights`](https://www.nuget.org/packages/Aspire.Hosting.Azure.ApplicationInsights) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
