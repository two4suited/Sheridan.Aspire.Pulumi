# Sheridan.Aspire.Pulumi.Azure.Base

The shared Azure layer: resource groups, user-assigned identities, `AddPulumiInfrastructure` for any other Azure resource, role definitions and the deterministic naming scheme.

Every Azure integration builds on this package. Every resource is placed in a resource group given to its `AddPulumiX` (`AddPulumiAzureResourceGroup`). Names are derived from the app, resource and stack names, shortened deterministically to fit each resource type's limits.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.Base
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

// Every Azure resource is placed in a resource group given to its AddPulumiX.
var rg = builder.AddPulumiAzureResourceGroup("shared");

var workloadIdentity = builder.AddPulumiAzureUserAssignedIdentity("workload-identity", rg)
    .WithLocation("westeurope");

// Let a GitHub Actions workflow sign in as the identity, without a secret.
workloadIdentity.WithFederatedCredential(
    "github",
    "https://token.actions.githubusercontent.com",
    "repo:my-org/my-repo:ref:refs/heads/main");

builder.Build().Run();
```

## Features

- Resource groups and user-assigned identities are hidden from the dashboard in [run mode](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi#readme).
- `AddPulumiAzureResourceGroup` adds the resource group that every `AddPulumiX` of an Azure resource takes; `.AsExisting("name")` uses a group that already exists. `WithResourceGroup(rg)` moves a resource, such as a private endpoint, to another group. `AddPulumiAzureResource` adds a `PulumiAzureResource` of your own. **Upgrading a deployed app from v3:** read the [resource groups guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/resource-groups/) first, because moving a resource to another group deletes its data.
- A resource group passed to `AsExisting` / `PublishAsExisting` is where the existing resource is, so it is used instead of the group the resource was added with.
- [`AsExisting`, `PublishAsExisting` and `RunAsExisting`](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/) for every resource that supports them, with names or parameters. A resource of your own takes them by implementing `IPulumiExistingResource` (and `IPulumiRunAsExistingResource`).
- [`AddPulumiInfrastructure` and `GetOutput`](#any-other-azure-resource) for Azure resources without a package.
- `AddPulumiAzureUserAssignedIdentity` for user-assigned managed identities. `AsExisting("name", "resource-group")` (or `PublishAsExisting`) uses an identity that already exists: it is looked up, and never changed or deleted.
- `WithFederatedCredential(name, issuer, subject, audience)` for [workload identity federation](#federated-credentials).
- `WithLocation` and `WithAzureName(AzureNameKind.X, "name")` to pin a location or a generated name.
- `AzureNaming` / `AzureNamingExtensions` implement the naming scheme; `AzureRoleDefinitions` maps built-in Azure roles.
- `IPulumiAzureResourceWithId` (namespace `Sheridan.Aspire.Pulumi.Azure.Network`; moved here from the Network package, which forwards it) exposes a resource's id to `WithNetworkSecurityPerimeter`. `PulumiNetworkSecurityPerimeterEnforcedAnnotation` marks resources in an Enforced perimeter association, which then set `publicNetworkAccess: SecuredByPerimeter`.

## Any other Azure resource

`AddPulumiInfrastructure` adds Azure resources that have no integration package, like Aspire's `AddAzureInfrastructure`, and `GetOutput` passes their outputs to apps:

```csharp
using Sheridan.Aspire.Pulumi.Azure.AppContainers; // Sheridan.Aspire.Pulumi.Azure.AppContainers package
using Sheridan.Aspire.Pulumi.Provisioning;        // PulumiExpr

var rg = builder.AddPulumiAzureResourceGroup("shared");
builder.AddPulumiAzureContainerAppEnvironment("env", rg); // where the apps are deployed
var maps = builder.AddPulumiInfrastructure("maps", rg, infra =>
{
    var account = $"{infra.AspireResource.Id}Account";
    infra.AddResourceInGroup(account, "azure-native:maps:Account")
        .Set("accountName", infra.NameFor(AzureNameKind.CognitiveServicesAccount))
        .Set("kind", "Gen2")
        .Set("sku.name", "G2");
    infra.AddOutput("clientId", PulumiExpr.Ref(account, "properties.uniqueId"));
});

var api = builder.AddDotnetProject("api", "../Api/Api.csproj");
if (builder.ExecutionContext.IsPublishMode) // 'aspire run' does not read a deployed stack's outputs
    api.WithEnvironment("MAPS_CLIENT_ID", maps.GetOutput("clientId"));
```

- `AddResourceInGroup` sets `resourceGroupName`, `location` and a tag; `regional: false` sets only `resourceGroupName` (child resources), and `AddResource(id, type)` sets nothing.
- `WithLocation`, `WithAzureName`, `WithPulumiStack` and `ConfigureInfrastructure` work as on other resources.
- The callbacks run more than once per deployment, so they must add the same things each time and have no side effects.
- Resource ids are shared by the whole stack: start them with `infra.AspireResource.Id`. `RenamedFrom(oldId)` keeps a renamed resource (not one with a `parent` option). If the Aspire name changes, `NameFor` composes a new Azure name: pin the old one with `WithAzureName`.
- Types are full tokens (`package:module:Type`), e.g. `random:index/randomPassword:RandomPassword`; two-part tokens fail.
- `infra.AddParameter(parameter)` passes an Aspire parameter into a property, keeping a secret out of `Pulumi.yaml`.
- Declaring an output twice fails.

See the [custom infrastructure guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/custom-infrastructure/).

## Federated credentials

`WithFederatedCredential` mirrors Aspire's method of the same name. `issuer` and `subject` are both strings, both parameters, or both `ReferenceExpression`s:

```csharp
var issuer = builder.AddParameter("service-connection-issuer");
var subject = builder.AddParameter("service-connection-subject");

var rg = builder.AddPulumiAzureResourceGroup("shared");
builder.AddPulumiAzureUserAssignedIdentity("release-identity", rg)
    .WithFederatedCredential("azure-devops", issuer, subject);
```

- `name` is the Azure name of the credential (3-120 characters), and must be unique on the identity.
- Several credentials are created one after another (`dependsOn`), because Azure rejects concurrent writes under one identity. Azure allows up to 20.
- Secret parameters are stored as encrypted stack config, not written to `Pulumi.yaml`.
- A `ReferenceExpression` can read outputs of the same stack. Outputs of another stack and endpoints of the app model (`GetEndpoint`) are not supported.
- When `audience` is omitted it is `api://AzureADTokenExchange`, or the US Government or China equivalent when `azure-native:environment` (`WithConfig` / `WithProviderConfig` on the stack), `ARM_ENVIRONMENT`, or `AZURE_ENVIRONMENT` says so. Those settings accept the azure-native aliases `public`/`AzureCloud`, `usgov`/`usgovernment`/`AzureUSGovernment`/`AzureUSGovernmentCloud`/`usgovernmentl4`, and `china`/`AzureChinaCloud`. When none of them is set, the public audience is written. Pass `audience` when the deploy cloud is chosen only by the Azure CLI, a metadata host (`metadataHost` / `ARM_METADATA_HOSTNAME`), or an ESC environment: those are not visible at publish time. See [decision 0003](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/reference/decisions/0003-user-assigned-identity-federated-credentials/).
- With `AsExisting`, the credentials are added to the existing identity, in that identity's resource group.

## Notes

- A resource and a group that Pulumi provisions must be bound to the same Pulumi stack. Binding them to different stacks throws a clear error instead of generating broken YAML.

## Learn more

- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
