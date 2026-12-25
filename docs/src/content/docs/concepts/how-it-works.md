---
title: How it works
description: The Pulumi pipeline model behind AddPulumiStack.
sidebar:
  order: 1
---

`AddPulumiStack` declares a Pulumi stack in your AppHost. There is no separate Pulumi project: the Aspire pipeline generates it.

- `aspire publish` writes `Pulumi.yaml` and `Pulumi.<stack>.yaml` (which imports the ESC environment) to `<output>/<name>/pulumi/`.
- `aspire deploy` checks `pulumi whoami`, creates the ESC environment and stack if missing, and runs `pulumi up`. State lives in Pulumi Cloud unless you use a [local backend](#local-backend). A `pulumi up` that fails only until a new role assignment takes effect (Foundry's Key Vault connection) is run again after a wait.
- `aspire destroy` (or `aspire do pulumi-destroy-<name>`) runs `pulumi destroy`, and runs it again when Entra ID refuses a delete for a moment.
- `aspire do pulumi-preview-<name>` runs `pulumi preview --diff` to show what a deployment would change. It deploys nothing and creates no stack; see [preview changes](/Sheridan.Aspire.Pulumi/integrations/core/sheridan-aspire-pulumi/#preview-changes) for what it can't show.

Cancelling a step (Ctrl+C or a cancellation token) interrupts the running `pulumi`, which cancels the update after the operations in flight and releases the stack lock. If it is still running after two minutes it is killed with its child processes. On Windows it can only be interrupted by Ctrl+C in a shared console; other cancellations kill it at once. A killed update can leave the stack locked: run `pulumi cancel` to unlock it.

Each stack contributes `pulumi-publish` → `pulumi-provision` → `pulumi-deploy` steps. The provision step first creates the infrastructure that apps consume (registry, environment, ...); the deploy step then regenerates the program and creates the apps. On a redeploy, resources that are already in state but no longer in the model, or that depend on an app, are targeted too so Pulumi can delete or update them instead of aborting. If a setting of an app still has no value then, the deploy step fails before anything is deployed instead of leaving the setting out ([details](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/src/Sheridan.Aspire.Pulumi/README.md#settings-that-cant-be-resolved)).

Infrastructure that reads from an app is created by the deploy step, after the app. For example, a [Web PubSub](/Sheridan.Aspire.Pulumi/integrations/messaging/sheridan-aspire-pulumi-azure-webpubsub/) hub whose event handler points at a container app or web app is deployed after that app, while the app only needs the service endpoint, so there is no cycle. Such references only work within one stack.

Environment variables that hold a secret parameter, or a value read from a secret stack output such as a PostgreSQL password connection string, are not written to `Pulumi.yaml`: the pipeline passes it to the program as encrypted stack config (`pulumi config set --secret`) before `pulumi up`. Container Apps store it as an app secret and AKS as a Kubernetes `Secret`. Secret API Management named values are passed the same way. See [secret outputs](/Sheridan.Aspire.Pulumi/integrations/core/sheridan-aspire-pulumi/#secret-outputs) and [secret parameters](/Sheridan.Aspire.Pulumi/integrations/core/sheridan-aspire-pulumi/#secret-parameters).

## Stack and ESC environment

The stack name defaults to the lower-cased Aspire environment, so `aspire deploy -e prod` targets stack `prod`; pass a second argument to `AddPulumiStack` to pin it. Both stack and ESC environments can be overridden on the command line:

```bash
aspire deploy -- --Pulumi:Stack=qa --Pulumi:Esc=shared/qa,myproj/qa
```

They can also be set via config or the `Pulumi__Stack` / `Pulumi__Esc` environment variables. `Pulumi:Stack` renames every stack of the AppHost; see [multiple stacks](/Sheridan.Aspire.Pulumi/concepts/multiple-stacks/#overriding-stack-names) to override them one by one. Use `.WithEscEnvironment("project/env1", "project/env2")` to import existing ESC environments (later ones override earlier ones); with none specified, `<name>/<stack>` is used and created on deploy if missing.

`aspire destroy` does not take arguments after `--` (Aspire CLI 17.0.1), so set the same override with the `Pulumi__Stack` / `Pulumi__Esc` environment variables when you destroy. Without it, `destroy` targets the default stack.

```bash
Pulumi__Stack=qa Pulumi__Esc=shared/qa,myproj/qa aspire destroy
```

To destroy one chosen stack with a command-line override, run its destroy step, which does take arguments after `--`. `<name>` is the name passed to `AddPulumiStack`, not the Pulumi stack name:

```bash
aspire do pulumi-destroy-<name> -- --Pulumi:Stack=qa --Pulumi:Esc=shared/qa,myproj/qa
```

Repeat every override you deployed with, including `Pulumi:Esc`. It destroys that stack only. With several stacks it does not destroy the ones that depend on it first, so destroy those before it. It did not ask for confirmation when run with `--non-interactive`.

For how deploys are ordered, see the [core package](/Sheridan.Aspire.Pulumi/integrations/core/sheridan-aspire-pulumi/).

## Local backend

To deploy without Pulumi Cloud or ESC (for example against an emulator), use a self-managed backend and plain stack config:

```csharp
builder.AddPulumiStack("my-app", "dev")
    .WithLocalBackend("/path/to/state")
    .WithConfig("azure-native:metadataHost", "localhost:4577");
```

With a non-Pulumi-Cloud backend (`WithLocalBackend`, `PULUMI_BACKEND_URL`, or a current `pulumi login` to a `file://`, `s3://`, `azblob://` or `gs://` URL) the pipeline skips `pulumi whoami` and ESC, creates the stack with `pulumi stack select` / `init`, and ignores `WithOrganization`. `WithConfig(key, value)` writes plain config to `Pulumi.<stack>.yaml` for any backend.

Secrets are encrypted with a passphrase (`PULUMI_CONFIG_PASSPHRASE`) unless the stack is created with another [secrets provider](/Sheridan.Aspire.Pulumi/integrations/core/sheridan-aspire-pulumi/#secrets-provider), such as `.WithSecretsProvider("azurekeyvault://my-vault.vault.azure.net/keys/pulumi")`. The provider's settings are read from the state of an existing stack.

## Region and Azure sign-in

Resources go to **East US** unless you say otherwise, and most can't be moved later, so set the region before the first deploy. The generated program has a `location` config value with the default `eastus`. Change it in one of these ways:

- on the stack: `builder.AddPulumiStack("my-app", "dev").WithConfig("location", "westus3")`;
- in the ESC environment `<project>/<stack>`, under `values` > `pulumiConfig`: `<project>:location: westus3`, where `<project>` is the stack's name in the AppHost (`my-app`) or the one given to `WithProjectName`. ESC needs Pulumi Cloud, the first deploy creates a missing environment empty, so create it beforehand, and `WithConfig` wins over it. `WithConfig` is the simpler way;
- for one resource: `WithLocation("westus3")`.

`azure-native:location` has no effect on the resources these packages create. With a private endpoint on a Container Apps environment, also call `WithLocation` on the environment before `AddPrivateEndpoint` when the location comes from ESC or there are several environments: the private DNS zone has the region in its name.

The [azure-native provider](https://www.pulumi.com/registry/packages/azure-native/installation-configuration/) signs in to Azure. Locally, run `az login` and it uses the CLI's current subscription (`az account set` changes it). In CI, use OpenID Connect (`ARM_USE_OIDC=true`) or a service principal (`ARM_CLIENT_SECRET`), in both cases with `ARM_CLIENT_ID`, `ARM_TENANT_ID` and `ARM_SUBSCRIPTION_ID` (outside GitHub Actions, OpenID Connect also needs `ARM_OIDC_TOKEN` or `ARM_OIDC_TOKEN_FILE_PATH`). Those sign in the provider only. Pushing images runs `az acr login`, so CI needs an Azure CLI login (such as the `azure/login` action) as well.

## Provider versions

The generated program names the provider versions the packages are tested with (azure-native 3.32.2, azuread 6.11.4, kubernetes 4.35.2), as the `version` option of every resource and function call, so each machine deploys with the same ones. Pulumi downloads a missing plugin itself. Use another version with `WithProviderVersion("azure-native", "3.x.y")` on the stack, or pass null to write none, which leaves the choice to Pulumi. An existing stack moves to the pinned version on its next deploy: the provision step moves its apps to the new provider without changing them, and the deploy step then updates them. With no version written, Pulumi asks the GitHub API for the newest release of a missing plugin, which limits anonymous calls, so set `GITHUB_TOKEN` in CI.

## Run mode

`aspire run` does not provision anything or read a deployed stack, so a value that comes from a stack output, such as a connection string, is not there. Referencing it fails with `Pulumi project for '<stack>' has not been generated yet`, even after `aspire deploy`, and `AsExisting` / `PublishAsExisting` do not change that. These work locally:

- `RunAsEmulator`: Cosmos DB, Storage, Service Bus, Event Hubs, SignalR (Serverless mode only), Web PubSub and App Configuration;
- `RunAsContainer`: Azure SQL, PostgreSQL and Redis;
- [`RunAsExisting`](/Sheridan.Aspire.Pulumi/concepts/existing-resources/#runasexisting): Key Vault, Storage, Service Bus, Event Hubs, Cosmos DB, SQL, PostgreSQL, Azure Cache for Redis, App Configuration, AI Search, SignalR and Web PubSub;
- `RunAsFoundryLocal`: Foundry;
- Entra ID registrations, which take their IDs from configuration or from `AsExistingApplication`.

For any other resource, pass the value only when publishing.

When the AppHost runs locally (`aspire start` / F5), deploy-only resources with no local counterpart (the stack, resource groups, container registry, Container Apps and App Service environments, sandbox groups, Entra ID registrations, user-assigned identities, Log Analytics workspaces, Application Insights, AKS and network resources) are hidden from the dashboard. They stay in the model for `aspire publish` / `aspire deploy`; call `HideInRunMode()` to hide your own.
