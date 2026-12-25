# Sheridan.Aspire.Pulumi.Azure.Functions

Azure Functions projects for Aspire, deployed to a Pulumi-provisioned compute environment.

`AddPulumiAzureFunctionsProject` mirrors `AddAzureFunctionsProject`: a project resource that sets the Functions environment variables and wires identity-based host storage (`AzureWebJobsStorage__blobServiceUri`, ...).

For a `net11.0` Functions project, use the `Azure.Functions.Sdk` project SDK (`<Project Sdk="Azure.Functions.Sdk/1.1.0">`) and replace the `Microsoft.Azure.Functions.Worker.Sdk` package reference with it. Keep the `Microsoft.Azure.Functions.Worker` reference. `Microsoft.Azure.Functions.Worker.Sdk` stops at `net10.0` and fails a `net11.0` build with `Invalid combination of TargetFramework and AzureFunctionsVersion is set`. Running the project locally also needs the [Azure Functions Core Tools](https://learn.microsoft.com/azure/azure-functions/functions-run-local).

The SDK generates a second project under `obj/` that names `Azure.Functions.Sdk` without a version, and building it can fail with `Could not resolve SDK "Azure.Functions.Sdk"`. Pinning the version in `global.json` (`"msbuild-sdks": { "Azure.Functions.Sdk": "1.1.0" }`) resolves it.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.Functions
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var storage = builder.AddPulumiStorage("storage", rg).RunAsEmulator();   // Sheridan.Aspire.Pulumi.Azure.Storage
var blobs = storage.AddBlobs("blobs");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

builder.AddPulumiAzureFunctionsProject("func", rg, "../MyFunctions/MyFunctions.csproj")
    // .WithHostStorage(storage)   // use your own storage account instead of the implicit one
    .WithReference(blobs)
    .WithComputeEnvironment(acaEnv);

builder.Build().Run();
```

## Features

- Deploys to Container Apps, Kubernetes or App Service. On App Service the image has to run as root: add `<ContainerUser>root</ContainerUser>` to the Functions project (see the [App Service package](../Sheridan.Aspire.Pulumi.Azure.AppService/README.md)).
- By default an implicit `funcstorage<hash>` storage account is created (Azurite in run mode); `WithHostStorage(storage)` replaces it.
- On Container Apps the app is deployed with `kind: functionapp`, `http` ingress and KEDA scale rules that follow the triggers. It has no maximum number of replicas (Azure allows 10 then) unless you set one with `WithPulumiContainerAppScale`.
- It keeps one instance when idle. If you set `minReplicas` to 0, note that Azure does not wake or scale it for a blob trigger that polls, only for one with an Event Grid source ([Azure's list](https://learn.microsoft.com/azure/container-apps/functions-overview#event-driven-scaling)).
- The environment identity is granted Storage Blob/Queue/Table Data Contributor plus Storage Account Contributor on the host storage, matching the official Bicep.
- `WithReference` sets the trigger and binding settings, as the official integration does, for:
  - Storage: the account, and its blob, queue, table and Data Lake services (`{name}__blobServiceUri`, ...).
  - Service Bus and Event Hubs: the namespace and its queues, topics, subscriptions, hubs and consumer groups (`{name}__fullyQualifiedNamespace`).
  - Cosmos DB: the account, databases and containers (`{name}__accountEndpoint`).

  Use the resource's name (or the `connectionName` you pass) as the trigger's `Connection`. The settings of the Aspire client integrations are set too.

## Notes

- Other resources, including single blob containers, storage queues and Data Lake file systems, only get `ConnectionStrings__{name}`, which triggers can't use. Reference the storage service for those (`AddBlobs`, `AddQueues`).
- With `WithAccessKeyAuthentication` on Cosmos DB the setting holds the URI of the Key Vault secret, which a trigger can't use. Use identity-based access (the default) for triggers.
- Not ported: launch-profile port discovery in run mode, `AZURE_CLIENT_ID` injection and the Durable Task scheduler APIs.
- Storage endpoints are read from stack outputs, which the first `aspire deploy` creates in its provision pass.

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.Functions`](https://www.nuget.org/packages/Aspire.Hosting.Azure.Functions) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
