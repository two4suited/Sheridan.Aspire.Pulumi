# Sheridan.Aspire.Pulumi.Azure.Sandboxes

Azure Container Apps Sandboxes as an Aspire compute environment, provisioned by Pulumi plus a data-plane deployment step.

`AddPulumiSandboxGroup` is a compute environment like `AddAzureSandboxGroup`. Compute resources that target it are built (linux/amd64), pushed to the group's registry and deployed as sandboxes.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.Sandboxes
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var sandboxes = builder.AddPulumiSandboxGroup("sandboxes", rg)
    .WithSystemAssignedIdentity();

var api = builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithExternalHttpEndpoints()
    .PublishAsAzureSandbox(new AzureSandboxOptions
    {
        Tier = AzureSandboxTier.Small,
        Endpoints = [new AzureSandboxEndpointOptions { Name = "http", Anonymous = true }],
    });

builder.Build().Run();
```

## Features

- Pulumi (ARM) half: the sandbox group, a Basic registry (`sandboxes-acr`), an image-pull identity (`sandboxes-mi`) with AcrPull, and *Container Apps SandboxGroup Data Owner* for the deployer.
- Data-plane half: a `sandbox-deploy-{resource}` pipeline step calls the Azure Dev Compute API after `pulumi up` to create the disk image, sandbox, lifecycle policy and ports.
- Options: `WithSystemAssignedIdentity` / `WithUserAssignedIdentity` / `WithNoManagedIdentity`, `WithAzureContainerRegistry`, `WithAcrPullIdentity`, `PublishAsExisting`, `WithSandboxIdentity`.
- `PublishAsExisting`: A null resource group means the group given when the resource was added, which then has to be `AsExisting`; otherwise generating the program fails.
- A port without `Anonymous = true` takes a Microsoft Entra ID sign-in from the tenant of the deployment.
- Auto-suspend enabled without a mode uses `Memory`.
- Sandbox egress is deny-by-default, and there is no option to add hosts. The environment variables and arguments open it only for:
  - the hosts of endpoint references (`WithReference(app)`, `app.GetEndpoint("http")`), also inside connection strings;
  - the hosts of `http`/`https` URLs in connection strings added with `WithReference(resource)` or `WithEnvironment(name, resource)`: the whole value, or a key such as `Endpoint` or `AccountEndpoint`.

  Anything else stays blocked, also when its host is in a variable: a literal string (`WithEnvironment("API_URL", "https://api.example.com")`, or `AzureAd__Instance` from the Entra ID integration), a parameter, or a Pulumi output passed directly (`WithEnvironment("KV", vault.VaultUri)`).
- To reference another sandbox of the group by URL or host, that app needs an external endpoint (`WithExternalHttpEndpoints()`). The deploy checks this before it changes anything.
- `WithSandboxIdentity(identity)` on an app also grants the identity the roles of the resources that the app references (the defaults, or those of `WithRoleAssignments`), when they are in the same Pulumi stack.
- Environment variables and arguments can reference endpoints of apps in the same group and in other compute environments, also inside connection strings. The sandbox is deployed after them. An app in another environment needs external endpoints (`WithExternalHttpEndpoints()`) for the sandbox to reach it.

## Notes

- The sandbox group is hidden from the dashboard in run mode.
- If a role was already granted to the identity by hand, remove that assignment before the next deploy, because Azure rejects a duplicate.
- **An app without `WithSandboxIdentity` gets no roles and no identity.** Its sandbox can't sign in, also when the group has identities (`WithSystemAssignedIdentity`, `WithUserAssignedIdentity`), so it can't use the Azure resources it references. A sandbox only gets the identity set with `WithSandboxIdentity`: the group's other identities are blocked. On an existing group, identities that this app model doesn't know of stay available to its sandboxes. For resources in another stack, assign the roles there or by hand.
- Endpoints in an AKS environment resolve to their in-cluster address, which a sandbox can't reach.
- The sandboxes are not tracked in Pulumi state; ownership is tracked with sandbox/disk-image labels and `aspire destroy` removes them before `pulumi destroy`.
- The group is created through azure-native's generic ARM resource (`Microsoft.App/sandboxGroups`, `2026-02-01-preview`) because the typed azure-native resource targets a different provider.
- Requires Docker or Podman and `az` (for `acr login`). Mounts and non-HTTP endpoints are rejected, as upstream.
- Deployed and checked in `westus2` on 2026-12-24 (see `e2e/results.md`); no preview feature had to be registered. It incurs cost.

## Parameters

`AsExisting` and `PublishAsExisting` also take parameters for the name and resource group, so each environment can name its own: see [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

```csharp
resource.AsExisting(builder.AddParameter("existing-name"), builder.AddParameter("existing-group"));
```

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.Sandboxes`](https://www.nuget.org/packages/Aspire.Hosting.Azure.Sandboxes) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
