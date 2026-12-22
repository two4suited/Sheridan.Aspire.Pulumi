# Sheridan.Aspire.Pulumi.Azure.KeyVault

Azure Key Vault provisioned by Pulumi, a drop-in for `AddAzureKeyVault`.

`AddPulumiAzureKeyVault` provisions a standard-SKU, RBAC-authorized vault. The vault URI is the connection string, so `WithReference(vault)` yields `ConnectionStrings__vault`.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.KeyVault
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env");   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var vault = builder.AddPulumiAzureKeyVault("vault")
    .AddSecret("api-key", builder.AddParameter("api-key", secret: true));

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithRoleAssignments(vault, AzureKeyVaultRole.KeyVaultSecretsUser)   // default is Key Vault Administrator, as upstream
    .WithReference(vault);

builder.Build().Run();
```

## Features

- Outputs: `vaultUri`, `name`, `id`.
- Secret parameters become secret Pulumi config entries named after the parameter. Set the value in the ESC environment or with `WithConfig("apiKey", value, secret: true)` on the stack (a value set with `pulumi config set` is lost, because every publish and deploy writes the stack file again).
- `AddSecret` throws when the vault already has a secret whose name differs only in case, or that would share its Pulumi id (`api-key` and `apiKey`). Two parameters that would share a config key, and one named `location`, fail generation.
- `GetSecret(name)` returns the secret URI for `WithEnvironment`: with the version for a secret added with `AddSecret`, and `https://<vault>/secrets/<name>` (the latest version) for a secret that is already in the vault. An app that uses it gets the same roles on the vault as one that calls `WithReference(vault)`.
- `PublishAsExisting` / `AsExisting` use an existing vault.
- `WithDeployerRoleAssignments(...)` grants the deploying principal roles (for example Secrets Officer) so Pulumi can write secrets under RBAC; secrets depend on that assignment.
- `WithNetworkSecurityPerimeter(nsp)` (`Sheridan.Aspire.Pulumi.Azure.Network`) in Enforced mode, the default, sets `publicNetworkAccess: SecuredByPerimeter` on a vault created here, so only the perimeter's access rules allow public traffic. Learning mode and existing resources are not modified; `ConfigureInfrastructure` overrides it. See the [Network README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#associating-resources-with-a-perimeter).

## Notes

- Not ported: `ReferenceExpression` secrets and `RunAsExisting`.

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.KeyVault`](https://www.nuget.org/packages/Aspire.Hosting.Azure.KeyVault) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
