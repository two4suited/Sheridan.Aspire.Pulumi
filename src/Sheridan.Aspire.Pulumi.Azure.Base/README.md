# Sheridan.Aspire.Pulumi.Azure.Base

The shared Azure layer: resource groups, user-assigned identities, role definitions and the deterministic naming scheme.

Every Azure integration builds on this package. By default a resource creates its own resource group; use `AddPulumiAzureResourceGroup` and `WithResourceGroup` to share one. Names are derived from the app, resource and stack names, shortened deterministically to fit each resource type's limits.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.Base
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var sharedRg = builder.AddPulumiAzureResourceGroup("shared-rg");

var workloadIdentity = builder.AddPulumiAzureUserAssignedIdentity("workload-identity")
    .WithResourceGroup(sharedRg)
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
- `AddPulumiAzureResourceGroup`, `WithResourceGroup(rg)` and `WithExistingResourceGroup("name")` for resource groups Pulumi does not manage.
- A resource group passed to `AsExisting` / `PublishAsExisting` is where the existing resource is, so it wins over `WithResourceGroup`.
- `AddPulumiAzureUserAssignedIdentity` for user-assigned managed identities. `AsExisting("name", "resource-group")` (or `PublishAsExisting`) uses an identity that already exists: it is looked up, and never changed or deleted.
- `WithFederatedCredential(name, issuer, subject, audience)` for [workload identity federation](#federated-credentials).
- `WithLocation` and `WithAzureName(AzureNameKind.X, "name")` to pin a location or a generated name.
- `AzureNaming` / `AzureNamingExtensions` implement the naming scheme; `AzureRoleDefinitions` maps built-in Azure roles.
- `IPulumiAzureResourceWithId` (namespace `Sheridan.Aspire.Pulumi.Azure.Network`; moved here from the Network package, which forwards it) exposes a resource's id to `WithNetworkSecurityPerimeter`. `PulumiNetworkSecurityPerimeterEnforcedAnnotation` marks resources in an Enforced perimeter association, which then set `publicNetworkAccess: SecuredByPerimeter`.

## Federated credentials

`WithFederatedCredential` mirrors Aspire's method of the same name. `issuer` and `subject` are both strings, both parameters, or both `ReferenceExpression`s:

```csharp
var issuer = builder.AddParameter("service-connection-issuer");
var subject = builder.AddParameter("service-connection-subject");

builder.AddPulumiAzureUserAssignedIdentity("release-identity")
    .WithFederatedCredential("azure-devops", issuer, subject);
```

- `name` is the Azure name of the credential (3-120 characters), and must be unique on the identity.
- Several credentials are created one after another (`dependsOn`), because Azure rejects concurrent writes under one identity. Azure allows up to 20.
- Secret parameters are stored as encrypted stack config, not written to `Pulumi.yaml`.
- A `ReferenceExpression` can read outputs of the same stack. Outputs of another stack and endpoints of the app model (`GetEndpoint`) are not supported.
- When `audience` is omitted it is `api://AzureADTokenExchange`, or the US Government or China equivalent when `azure-native:environment` (`WithConfig` / `WithProviderConfig` on the stack), `ARM_ENVIRONMENT`, or `AZURE_ENVIRONMENT` says so. Those settings accept the azure-native aliases `public`/`AzureCloud`, `usgov`/`usgovernment`/`AzureUSGovernment`/`AzureUSGovernmentCloud`/`usgovernmentl4`, and `china`/`AzureChinaCloud`. When none of them is set, the public audience is written. Pass `audience` when the deploy cloud is chosen only by the Azure CLI, a metadata host (`metadataHost` / `ARM_METADATA_HOSTNAME`), or an ESC environment: those are not visible at publish time. See [decision 0003](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/reference/decisions/0003-user-assigned-identity-federated-credentials/).
- With `AsExisting`, the credentials are added to the existing identity, in its own resource group.

## Notes

- `WithResourceGroup` is a same-program reference: both resources must be bound to the same Pulumi stack. Binding them to different stacks throws a clear error instead of generating broken YAML.

## Learn more

- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
