# Sheridan.Aspire.Pulumi.Azure.CosmosDB

Azure Cosmos DB provisioned by Pulumi, a drop-in for `AddAzureCosmosDB`.

`AddPulumiCosmosDB` provisions a serverless NoSQL account with Entra-only authentication (`disableLocalAuth: true`), so there are no connection-string keys in the cloud. Databases and containers are added as in the official integration.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.CosmosDB
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env");   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var cosmos = builder.AddPulumiCosmosDB("cosmos")
    .RunAsEmulator();   // local emulator for `aspire run`; real account on publish/deploy
cosmos.AddCosmosDatabase("appdb").AddContainer("items", "/id");

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithReference(cosmos);

builder.Build().Run();
```

## Features

- `AddCosmosDatabase(name, databaseName?)` / `AddContainer(name, partitionKeyPath(s), containerName?)` with per-database and per-container connection strings.
- `WithReference(cosmos)` is enough for data access: the hosting compute environment's identity gets *Cosmos DB Built-in Data Contributor* scoped to the account.
- `RunAsEmulator`, `RunAsPreviewEmulator`, `RunAsClassicEmulator` plus `WithDataVolume`, `WithGatewayPort`, `WithPartitionCount`, `WithDataExplorer` (adds a "Data Explorer" link on both the `cosmos` resource and the emulator container in the dashboard; the emulator's health endpoint is shown in details only).
- With `RunAsEmulator()` (vNext), the declared databases and containers (including partition key paths) are created in the emulator once its `/ready` probe passes, and projects that reference the account, a database or a container wait until that has finished. `RunAsClassicEmulator()` (image tag `stable`, as in the official integration) has no probe endpoint, so it is considered ready once the data plane answers a signed request, and the databases and containers are created then. Creation uses the emulator's REST API, so there is no extra SDK dependency and it works on arm64.
- `WithDefaultAzureSku()` switches from serverless; `WithAccessKeyAuthentication()` keeps local auth on and stores the connection strings and key as secrets in a Key Vault created for the account. Pulumi keeps them encrypted in the stack's state. Versions up to 3.6.0 did not mark them as secret, so earlier state and update history may hold them as plain text: regenerate the access keys after upgrading if others can read that state.
- `ConfigureInfrastructure(i => i.CosmosDBAccount.Set(...))` edits the generated resources. Alias: `AddPulumiAzureCosmosDB`.
- `WithNetworkSecurityPerimeter(nsp)` (`Sheridan.Aspire.Pulumi.Azure.Network`) in Enforced mode, the default, sets `publicNetworkAccess: SecuredByPerimeter` on an account created here, so only the perimeter's access rules allow public traffic. Learning mode and existing resources are not modified; `ConfigureInfrastructure` overrides it. See the [Network README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#associating-resources-with-a-perimeter).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.CosmosDB`](https://www.nuget.org/packages/Aspire.Hosting.Azure.CosmosDB) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
