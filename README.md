# Sheridan.Aspire.Pulumi

Aspire hosting integrations that provision Azure infrastructure with [Pulumi](https://www.pulumi.com) instead of Bicep/ARM. Each package mirrors the official `Aspire.Hosting.Azure.*` integration (`AddPulumiX` instead of `AddAzureX`, same `WithX` calls), so swapping Bicep for Pulumi is a drop-in change in your AppHost.

**Documentation: https://brianpsheridan.com/Sheridan.Aspire.Pulumi/**

## Quick start

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.AppContainers
dotnet add package Sheridan.Aspire.Pulumi.Azure.CosmosDB
```

```csharp
using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base; // AddPulumiAzureResourceGroup

var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev")
    .WithOrganization("my-org")
    .WithUniqueNames("my-org"); // some Azure names are shared by everyone; use something of your own

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);
var cosmos = builder.AddPulumiCosmosDB("cosmos", rg);
cosmos.AddCosmosDatabase("appdb").AddContainer("items", "/id");

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithExternalHttpEndpoints()
    .WithComputeEnvironment(acaEnv)
    .WithReference(cosmos);

builder.Build().Run();
```

`AddDotnetProject` comes from the `Aspire.Hosting.Dotnet` package (Aspire 17) and replaces the now-obsolete `AddProject<Projects.X>`; the path is relative to the AppHost project.

Then `aspire publish` to generate the Pulumi program, or `aspire deploy` to deploy it. Prerequisites: the .NET 11 SDK (packages target `net11.0`, so the AppHost must too), the Aspire CLI, the Pulumi CLI (`pulumi login`) and an Azure subscription you are signed in to (`az login`).

Resources are created in East US by default; see [region and Azure sign-in](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/get-started/quick-start/#region-and-azure-sign-in) before the first deploy. `aspire run` does not provision Azure resources: locally, a resource your app connects to needs an emulator, a container or `RunAsExisting`, where its package has one.

## Packages

Packages are published to [nuget.org](https://www.nuget.org/profiles/two4suited) (and mirrored to GitHub Packages) when a `vX.Y.Z` tag is pushed, so a plain `dotnet add package <PackageId>` works with no extra feed. Each package's page on nuget.org is `https://www.nuget.org/packages/<PackageId>`.

The package id equals the folder name under `src/`, and namespaces match the package ids. Each package has its own README with usage details.

| Area | Package | Provisions |
| --- | --- | --- |
| Core | [`Sheridan.Aspire.Pulumi`](src/Sheridan.Aspire.Pulumi) | Stack resource, program/YAML generation, Pulumi CLI pipeline (`AddPulumiStack`, `DependsOnStack`) |
|  | [`Sheridan.Aspire.Pulumi.Provisioning`](src/Sheridan.Aspire.Pulumi.Provisioning) | `ConfigureInfrastructure` support to tweak generated resources |
|  | [`Sheridan.Aspire.Pulumi.Azure`](src/Sheridan.Aspire.Pulumi.Azure) | Shared Azure interfaces (managed identity, container app customization) |
|  | [`Sheridan.Aspire.Pulumi.Azure.Base`](src/Sheridan.Aspire.Pulumi.Azure.Base) | Resource groups, identities, any other Azure resource (`AddPulumiInfrastructure`), role definitions, naming |
| Compute | [`Sheridan.Aspire.Pulumi.Azure.AppContainers`](src/Sheridan.Aspire.Pulumi.Azure.AppContainers) | Azure Container Apps environment |
|  | [`Sheridan.Aspire.Pulumi.Azure.AppService`](src/Sheridan.Aspire.Pulumi.Azure.AppService) | Azure App Service environment |
|  | [`Sheridan.Aspire.Pulumi.Azure.Kubernetes`](src/Sheridan.Aspire.Pulumi.Azure.Kubernetes) | Azure Kubernetes Service |
|  | [`Sheridan.Aspire.Pulumi.Azure.Sandboxes`](src/Sheridan.Aspire.Pulumi.Azure.Sandboxes) | Container Apps Sandboxes |
|  | [`Sheridan.Aspire.Pulumi.Azure.Functions`](src/Sheridan.Aspire.Pulumi.Azure.Functions) | Azure Functions projects |
|  | [`Sheridan.Aspire.Pulumi.Azure.FrontDoor`](src/Sheridan.Aspire.Pulumi.Azure.FrontDoor) | Azure Front Door |
|  | [`Sheridan.Aspire.Pulumi.Azure.ContainerRegistry`](src/Sheridan.Aspire.Pulumi.Azure.ContainerRegistry) | Azure Container Registry |
| Data | [`Sheridan.Aspire.Pulumi.Azure.CosmosDB`](src/Sheridan.Aspire.Pulumi.Azure.CosmosDB) | Azure Cosmos DB |
|  | [`Sheridan.Aspire.Pulumi.Azure.Sql`](src/Sheridan.Aspire.Pulumi.Azure.Sql) | Azure SQL |
|  | [`Sheridan.Aspire.Pulumi.Azure.PostgreSQL`](src/Sheridan.Aspire.Pulumi.Azure.PostgreSQL) | PostgreSQL flexible server |
|  | [`Sheridan.Aspire.Pulumi.Azure.Redis`](src/Sheridan.Aspire.Pulumi.Azure.Redis) | Azure Cache for Redis / Managed Redis |
|  | [`Sheridan.Aspire.Pulumi.Azure.Storage`](src/Sheridan.Aspire.Pulumi.Azure.Storage) | Blobs, queues, tables, Data Lake (Azurite emulator or existing account for local runs) |
|  | [`Sheridan.Aspire.Pulumi.Azure.Kusto`](src/Sheridan.Aspire.Pulumi.Azure.Kusto) | Azure Data Explorer |
|  | [`Sheridan.Aspire.Pulumi.Azure.Search`](src/Sheridan.Aspire.Pulumi.Azure.Search) | Azure AI Search |
| Messaging | [`Sheridan.Aspire.Pulumi.Azure.ServiceBus`](src/Sheridan.Aspire.Pulumi.Azure.ServiceBus) | Service Bus |
|  | [`Sheridan.Aspire.Pulumi.Azure.EventHubs`](src/Sheridan.Aspire.Pulumi.Azure.EventHubs) | Event Hubs |
|  | [`Sheridan.Aspire.Pulumi.Azure.SignalR`](src/Sheridan.Aspire.Pulumi.Azure.SignalR) | SignalR Service |
|  | [`Sheridan.Aspire.Pulumi.Azure.WebPubSub`](src/Sheridan.Aspire.Pulumi.Azure.WebPubSub) | Web PubSub |
|  | [`Sheridan.Aspire.Pulumi.Azure.ConnectorNamespace`](src/Sheridan.Aspire.Pulumi.Azure.ConnectorNamespace) | Connector namespaces (preview) |
| AI | [`Sheridan.Aspire.Pulumi.Azure.CognitiveServices`](src/Sheridan.Aspire.Pulumi.Azure.CognitiveServices) | Azure OpenAI |
|  | [`Sheridan.Aspire.Pulumi.Azure.Foundry`](src/Sheridan.Aspire.Pulumi.Azure.Foundry) | Microsoft Foundry: projects, deployments, agents |
| Config & security | [`Sheridan.Aspire.Pulumi.Azure.KeyVault`](src/Sheridan.Aspire.Pulumi.Azure.KeyVault) | Key Vault |
|  | [`Sheridan.Aspire.Pulumi.Azure.AppConfiguration`](src/Sheridan.Aspire.Pulumi.Azure.AppConfiguration) | App Configuration |
|  | [`Sheridan.Aspire.Pulumi.Azure.ApiManagement`](src/Sheridan.Aspire.Pulumi.Azure.ApiManagement) | API Management (core: APIs, OpenAPI import, backends, products, policies) |
|  | [`Sheridan.Aspire.Pulumi.Azure.EntraId`](src/Sheridan.Aspire.Pulumi.Azure.EntraId) | Entra ID app registrations: scopes, app roles, API permissions and consent, federated credentials (`AddPulumiEntraId`, mirrors `Aspire.Hosting.Azure.EntraId`; preferred) |
|  | [`Sheridan.Aspire.Pulumi.Entra`](src/Sheridan.Aspire.Pulumi.Entra) | Lower-level Azure AD app registration through the `azuread` provider (`AddPulumiAzureAdAppRegistration`); prefer `EntraId` |
| Networking | [`Sheridan.Aspire.Pulumi.Azure.Network`](src/Sheridan.Aspire.Pulumi.Azure.Network) | VNets, subnets, private endpoints, private DNS |
| Monitoring | [`Sheridan.Aspire.Pulumi.Azure.OperationalInsights`](src/Sheridan.Aspire.Pulumi.Azure.OperationalInsights) | Log Analytics workspaces |
|  | [`Sheridan.Aspire.Pulumi.Azure.ApplicationInsights`](src/Sheridan.Aspire.Pulumi.Azure.ApplicationInsights) | Application Insights |

## How it works

`AddPulumiStack` declares a Pulumi stack in your AppHost. There is no separate Pulumi project: the Aspire pipeline generates it.

- `aspire publish` writes `Pulumi.yaml` and `Pulumi.<stack>.yaml` (which imports the ESC environment) to `<output>/<name>/pulumi/`.
- `aspire deploy` checks `pulumi whoami`, creates the ESC environment and stack if missing, and runs `pulumi up`. State lives in Pulumi Cloud, unless a local backend is configured (`WithLocalBackend(...)`, `PULUMI_BACKEND_URL` or `pulumi login file://...`), in which case `whoami` and ESC are skipped and the stack is created with `pulumi stack init`; see the [core package README](src/Sheridan.Aspire.Pulumi/README.md#local-backend-no-pulumi-cloud-no-esc).
- `aspire destroy` (or `aspire do pulumi-destroy-<name>`) runs `pulumi destroy`.
- `aspire do pulumi-preview-<name>` runs `pulumi preview` and deploys nothing; see [preview changes](src/Sheridan.Aspire.Pulumi/README.md#preview-changes). With a self-managed backend, `WithSecretsProvider` [encrypts secrets with a key service](src/Sheridan.Aspire.Pulumi/README.md#secrets-provider) such as Azure Key Vault.

The stack name defaults to the lower-cased Aspire environment, so `aspire deploy -e prod` targets stack `prod`; pass a second argument to `AddPulumiStack` to pin it. Both stack and ESC environments can be overridden on the command line:

```bash
aspire deploy -- --Pulumi:Stack=qa --Pulumi:Esc=shared/qa,myproj/qa
```

(also settable via config or the `Pulumi__Stack` / `Pulumi__Esc` environment variables). `Pulumi:Stack` renames every stack of the AppHost; with several stacks, override them one by one with `Pulumi:Stacks:<name>`, where `<name>` is the name passed to `AddPulumiStack` (it wins over `Pulumi:Stack`). If two stacks end up with the same project and stack name, `aspire publish`, `deploy` and `destroy` fail before they run Pulumi, because each stack would delete the other's resources. Use `.WithEscEnvironment("project/env1", "project/env2")` to import existing ESC environments (later ones override earlier ones); with none specified, `<name>/<stack>` is used and created on deploy if missing. For how deploys are ordered, see the [core package README](src/Sheridan.Aspire.Pulumi/README.md).

`aspire destroy` does not take arguments after `--` (Aspire CLI 17.0.1), so set the same override with the `Pulumi__Stack` / `Pulumi__Esc` environment variables when you destroy. Without it, `destroy` targets the default stack.

```bash
Pulumi__Stack=qa Pulumi__Esc=shared/qa,myproj/qa aspire destroy
```

To destroy one chosen stack with a command-line override, run its destroy step, which does take arguments after `--`. `<name>` is the name passed to `AddPulumiStack`, not the Pulumi stack name:

```bash
aspire do pulumi-destroy-<name> -- --Pulumi:Stack=qa --Pulumi:Esc=shared/qa,myproj/qa
```

Repeat every override you deployed with, including `Pulumi:Esc`. It destroys that stack only. With several stacks it does not destroy the ones that depend on it first, so destroy those before it. It did not ask for confirmation when run with `--non-interactive`.

## Resource naming

Azure names are built from the app (Pulumi project) name, the Aspire resource name and the stack name, shortened deterministically (with a hash only when lossy) to fit each resource type's limits. Some names are shared by all of Azure: `WithUniqueNames("<yours>")` on the stack makes them yours. Pin one with `WithAzureName(AzureNameKind.X, "name")`. See [docs/naming.md](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Multiple stacks

Split resources across Pulumi stacks (own project directory, own ESC environment) by adding more than one `AddPulumiStack` and binding each resource with `.WithPulumiStack(...)`:

```csharp
var identityStack = builder.AddPulumiStack("my-app-identity", "identity-dev")
    .WithProjectName("my-app")
    .WithOrganization("my-org")
    .WithEscEnvironment("identity/dev");

builder.AddPulumiAzureAdAppRegistration("app-registration")
    .WithPulumiStack(identityStack);

var azureStack = builder.AddPulumiStack("my-app", "azure-dev")
    .WithProjectName("my-app")
    .WithOrganization("my-org")
    .WithEscEnvironment("azure/dev")
    .DependsOnStack(identityStack);

// A group is in one stack, like the resources in it.
var rg = builder.AddPulumiAzureResourceGroup("shared").WithPulumiStack(azureStack);
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg)
    .WithPulumiStack(azureStack);
```

- With more than one stack in the model, every stack-bound resource must call `.WithPulumiStack(...)` explicitly; otherwise generation fails and names the resource. With a single stack, unbound resources belong to it.
- `.WithProjectName(...)` groups several stacks under one Pulumi project in the backend (here `my-org/my-app/identity-dev` and `my-org/my-app/azure-dev`, so stack names must differ); it defaults to the Aspire resource name.
- `.DependsOnStack(...)` makes `aspire deploy` fully deploy the dependency before provisioning this stack. At publish it links the two stacks, so what one may read of the other is resolved; publishing either then also runs the other's resources, and fails if they fail. References between resources in different stacks create the same ordering automatically. `aspire destroy` runs in the reverse order.
- Data and network resources can be in other stacks than the apps: a role for a compute environment's identity (storage, Key Vault, Cosmos DB and so on) is assigned in the environment's stack, which reads the resource through a `StackReference`, and an environment can use a delegated subnet of another stack. Anything else that reads another stack's resources (such as Azure SQL database users or a Front Door origin) has to stay in one stack, and `aspire publish` says what to move. Linked stacks must use the same Pulumi backend.

## Breaking changes

- **Application Insights (`Sheridan.Aspire.Pulumi.Azure.ApplicationInsights`, issue #392):** `WithReference` sets `APPLICATIONINSIGHTS_CONNECTION_STRING` instead of `ConnectionStrings__<name>`, as the official integration does. Code that reads `GetConnectionString("<name>")` must read the new variable.
- **Entra ID (`Sheridan.Aspire.Pulumi.Azure.EntraId`, issue #144):** `WithRedirectUris`, `WithApplicationOwners`, `WithServicePrincipalOwners`, `WithOwners` and `WithIdTokenIssuance` now throw `InvalidOperationException` on existing applications instead of silently doing nothing, and `AsExistingApplication` throws if such settings were applied first. `WithReference` gains optional connection and downstream-API key parameters. See [decision 0002](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/reference/decisions/0002-entraid-upstream-sync/).
- **Entra ID (issue #320):** `WithApiPermissions` with a scope of an existing application throws `InvalidOperationException` unless the scope has its real ID (`EntraIdScope.Id`). Before, a made-up ID was used.
- **Web PubSub (`Sheridan.Aspire.Pulumi.Azure.WebPubSub`, issue #331):** `AddEventHandler` without a `userEventPattern` now receives all user events (`*`) instead of none. A null or empty pattern throws `ArgumentException`.
- **Generated ids (issue #306):** two resources that get the same Pulumi id (for example `insights-law` and the workspace of `insights`) fail generation instead of one silently replacing the other, and so do Key Vault secrets whose names differ only in case or share an id (`api-key`, `apiKey`), and parameters that share a config key. Rename one of them. For custom contributors, `PulumiProgram.Variables`, `Resources` and `Outputs` are now `PulumiProgramSection`: assigning a different definition to an existing id throws, `Replace(id, definition)` replaces it. `PulumiInfrastructure.AddResource` with an existing id throws; change that resource with `GetResource(id)`.
- **Names (issue #333):** a `WithAzureName` that no generated resource uses fails generation and lists what the resource supports.
- **Functions (`Sheridan.Aspire.Pulumi.Azure.Functions`, issue #295):** `WithReference` to Storage, Service Bus, Event Hubs and Cosmos DB sets `{name}__blobServiceUri`, `{name}__fullyQualifiedNamespace`, `{name}__accountEndpoint` and similar settings instead of `ConnectionStrings__{name}`. Code that reads `GetConnectionString(name)` must use the Aspire client integrations or the new settings.
- **Service Bus (issue #347):** the `FilterType` of an `AzureServiceBusRule` is `CorrelationFilter` by default, as in the official integration. It was `SqlFilter`, which ignored `CorrelationFilter`, so the rule let every message through. Set `FilterType = AzureServiceBusFilterType.SqlFilter` to keep a rule that matches everything.

## Repository layout

- `src/`: one class library per package (`Sheridan.Aspire.Pulumi*`).
- `tests/`: unit tests; run with `dotnet test Sheridan.Aspire.Pulumi.slnx`. The tests that run the Pulumi CLI are skipped when it is not installed. `scripts/check.sh` builds, tests and builds the docs site. GitHub Actions runs the tests on pull requests from others and before a release is published; the owner runs the script instead.
- `e2e/`: test apps that run the packages locally and deploy them to Azure; see [e2e/README.md](e2e/README.md).
- `docs/`: the [documentation site](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/) (Astro Starlight; run `npm install && npm run dev` in `docs/`), including the [naming scheme](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/), [provisioning / `ConfigureInfrastructure`](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/) and per-service overlay notes, and the [release notes](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/reference/release-notes/).

See [CLAUDE.md](CLAUDE.md) for how new resource integrations are added.

## License

[MIT](LICENSE)
