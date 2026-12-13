# Sheridan.Aspire.Pulumi.Azure.AppService

Azure App Service environment provisioned by Pulumi, a drop-in for `AddAzureAppServiceEnvironment`.

`AddPulumiAzureAppServiceEnvironment` is a compute environment that deploys your projects as web apps on an App Service plan, with a registry, identities and optional dashboard and Application Insights.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.AppService
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var appSvc = builder.AddPulumiAzureAppServiceEnvironment("appsvc")
    .WithSku("P1V3", "Premium")
    .WithDashboard(false);

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithExternalHttpEndpoints()
    .WithComputeEnvironment(appSvc);

builder.Build().Run();
```

## Features

- `WithSku(skuName, skuTier)` sets the App Service plan SKU (default P0V3 / Premium).
- `WithDashboard` enables or disables the Aspire dashboard site (default enabled).
- `WithAzureApplicationInsights` wires the environment to Application Insights.
- Other resources in the same stack can point at a web app's URL (e.g. Web PubSub event handlers).
- Reachable through `ConfigureInfrastructure`: the registry, dashboard site, Log Analytics, App Insights and identities.
- An app setting built from a secret parameter or read from a secret stack output is [passed as encrypted stack config](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/src/Sheridan.Aspire.Pulumi/README.md#secret-outputs-and-parameters), not written to `Pulumi.yaml`.

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.AppService`](https://www.nuget.org/packages/Aspire.Hosting.Azure.AppService) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Front Door Private Link

With `Sheridan.Aspire.Pulumi.Azure.FrontDoor`, `appSvc.WithAzureFrontDoorPrivateLink(frontDoor)` disables public network access (`publicNetworkAccess: Disabled`) on every workload web app in the environment (not the dashboard) and links each one to Front Door. The private endpoint connections must be approved on each website after deployment. See the [Front Door README](../Sheridan.Aspire.Pulumi.Azure.FrontDoor/README.md#private-link-to-app-service).
