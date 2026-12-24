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

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var vault = builder.AddPulumiAzureKeyVault("vault", rg)
    .AddSecret("api-key", builder.AddParameter("api-key", secret: true));

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithRoleAssignments(vault, AzureKeyVaultRole.KeyVaultSecretsUser)   // default is Key Vault Administrator, as upstream
    .WithReference(vault);

builder.Build().Run();
```

## Features

- Outputs: `vaultUri`, `name`, `id`.
- `AddSecret` writes the parameter's value (from `Parameters:api-key`, user secrets, `Parameters__api-key` or the deploy prompt) to the vault. It is passed to Pulumi as encrypted stack config, never written to `Pulumi.yaml`.
- A parameter without a value is read from the secret config entry named after it: set it in the ESC environment or with `WithConfig("apiKey", value, secret: true)` on the stack (a value set with `pulumi config set` is lost, because every publish and deploy writes the stack file again).
- When there are both, **the parameter's value wins**. Up to 3.8.0 only the config entry was read, so if the two differ, the first deploy after an upgrade changes the secret in the vault. Remove the parameter's value to keep using the config entry.
- `aspire deploy` asks for a parameter that has no value and saves what you type, so that is the value too. If you have only been using the config entry, check what Aspire has saved for the parameter before you upgrade.
- A value the parameter generates (`GenerateParameterDefault`) is used too: check that it stays the same between your deploys, or the secret gets a new version each time.
- `AddSecret` throws when the vault already has a secret whose name differs only in case, or that would share its Pulumi id (`api-key` and `apiKey`). Two parameters that would share a config key, and one named `location`, fail generation.
- `aspire destroy` deletes a vault's secrets together with a vault this stack creates. In an existing vault, or when you remove an `AddSecret`, each secret is deleted through the vault itself, so the deploying principal needs a role that allows it (such as `WithDeployerRoleAssignments(AzureKeyVaultRole.KeyVaultSecretsOfficer)`) and a network path to the vault. A stack deployed with an earlier version needs one `aspire deploy` before `aspire destroy` leaves its secrets to the vault.
- `GetSecret(name)` returns the secret URI for `WithEnvironment`: with the version for a secret added with `AddSecret`, and `https://<vault>/secrets/<name>` (the latest version) for a secret that is already in the vault. An app that uses it gets the same roles on the vault as one that calls `WithReference(vault)`.
- `PublishAsExisting` / `AsExisting` use an existing vault. A null resource group means the group given when the resource was added, which then has to be `AsExisting`; otherwise generating the program fails.
- Roles given with `WithRoleAssignments` apply with or without `WithReference`.
- `WithDeployerRoleAssignments(...)` grants the deploying principal roles (for example Secrets Officer) so Pulumi can write secrets under RBAC; secrets depend on that assignment.
- `WithNetworkSecurityPerimeter(nsp)` (`Sheridan.Aspire.Pulumi.Azure.Network`) in Enforced mode, the default, sets `publicNetworkAccess: SecuredByPerimeter` on a vault created here, so only the perimeter's access rules allow public traffic. Learning mode and existing resources are not modified; `ConfigureInfrastructure` overrides it. See the [Network README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#associating-resources-with-a-perimeter).

## Private endpoint

A private endpoint turns public network access off for the vault. See [private endpoint targets](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#private-endpoint-targets).

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var subnet = builder.AddPulumiVirtualNetwork("vnet", rg).AddSubnet("endpoints", "10.0.2.0/24");
subnet.AddPrivateEndpoint(builder.AddPulumiAzureKeyVault("vault", rg));
```

## Notes

- Not ported: `ReferenceExpression` secrets.

## Existing resources

`AsExisting` / `PublishAsExisting` use it when publishing. `RunAsExisting` uses the deployed one under `aspire run`.

```csharp
builder.AddPulumiAzureKeyVault("kv", rg)
    .PublishAsExisting("shared-vault", "shared-rg")
    .RunAsExisting("shared-vault");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.KeyVault`](https://www.nuget.org/packages/Aspire.Hosting.Azure.KeyVault) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
