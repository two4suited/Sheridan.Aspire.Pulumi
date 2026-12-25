# Sheridan.Aspire.Pulumi

The core of the Sheridan.Aspire.Pulumi family: turns an Aspire AppHost into a Pulumi program and drives `pulumi up` / `pulumi destroy` from the Aspire pipeline.

`AddPulumiStack` declares a Pulumi stack in your AppHost. There is no separate Pulumi project to maintain: `aspire publish` generates `Pulumi.yaml` and `Pulumi.<stack>.yaml` from the resources bound to the stack, and `aspire deploy` runs `pulumi up` (creating the ESC environment and stack if missing). Resource packages such as `Sheridan.Aspire.Pulumi.Azure.CosmosDB` contribute resources to the stack.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev")
    .WithOrganization("my-org")
    .WithEscEnvironment("my-app/dev");   // optional; defaults to <name>/<stack>

// Add resources from the other packages, e.g.:
var rg = builder.AddPulumiAzureResourceGroup("shared");
// var cosmos = builder.AddPulumiCosmosDB("cosmos", rg);

builder.Build().Run();
```

## Features

- `PulumiStackResource`, `PulumiProgram`, `PulumiCli` and `PulumiOutputReference`: the stack, the generated program, the Pulumi CLI wrapper and cross-resource output references. A `PulumiOutputReference` assigned as a value in the generated program (for example through `ConfigureInfrastructure`) is written as the expression behind that output when it belongs to the same stack; a reference to another stack's output, or to an output the stack does not declare, fails when the program is generated.
- `AddPulumiStack(name, stack?)`, `WithOrganization`, `WithProjectName`, `WithEscEnvironment`, `WithLocalBackend`, `WithSecretsProvider`, `WithConfig`, `WithProviderConfig` and `DependsOnStack`.
- Pipeline steps for `aspire publish`, `aspire deploy` and `aspire destroy` (`pulumi whoami` check, ESC/stack creation, `pulumi up`, `pulumi destroy`), and a [preview step](#preview-changes) per stack. State lives in Pulumi Cloud unless a local backend is used (see below).
- With a single stack in the AppHost, resources belong to it without `WithPulumiStack(...)`, including their output references.
- Multiple stacks: bind each resource to its stack with `WithPulumiStack(...)` and order stacks with `DependsOnStack(...)` or simply by referencing resources across them.
- Command-line overrides: `aspire deploy -- --Pulumi:Stack=qa --Pulumi:Esc=shared/qa` (also `Pulumi__Stack` / `Pulumi__Esc` environment variables). `aspire destroy` does not take arguments after `--`, so use the environment variables there; without them it targets the default stack. To destroy one stack only, `aspire do pulumi-destroy-<name> -- --Pulumi:Stack=qa --Pulumi:Esc=shared/qa` does take them (repeat every override you deployed with) (`<name>` is the name passed to `AddPulumiStack`); it does not destroy dependent stacks first. `Pulumi:Stack` renames every stack; `Pulumi:Stacks:<name>` renames the one added as `AddPulumiStack("<name>")` and wins over it. Two stacks that resolve to the same backend, organization, project and stack name are rejected, because each would delete the other's resources.

## Local backend (no Pulumi Cloud, no ESC)

`aspire deploy` / `aspire destroy` work against a self-managed Pulumi backend, e.g. for an emulator:

```csharp
builder.AddPulumiStack("my-app", "dev")
    .WithLocalBackend("/path/to/state")                                // or omit to rely on PULUMI_BACKEND_URL / `pulumi login file://...`
    .WithProviderConfig("azure-native", "metadataHost", "localhost:4577")   // = WithConfig("azure-native:metadataHost", ...)
    .WithConfig("app:apiKey", builder.Configuration["ApiKey"]!, secret: true);                        // encrypted secret config
```

When the backend is not Pulumi Cloud (`WithLocalBackend`, `PULUMI_BACKEND_URL`, or a current `pulumi login` to a `file://`, `s3://`, `azblob://` or `gs://` URL), the pipeline skips `pulumi whoami` and the ESC environment create/import (no `environment:` entry is written to `Pulumi.<stack>.yaml`), creates the stack with `pulumi stack select` / `pulumi stack init`, and ignores `WithOrganization`. Set `PULUMI_CONFIG_PASSPHRASE` (empty string for none) for the passphrase secrets provider. `WithLocalBackend(path)` sets `PULUMI_BACKEND_URL` on this stack's `pulumi` child processes only (so stacks can use different backends); relative paths are made absolute; the default is `file://~`. `WithConfig(key, value)` writes plain config under `config:` in `Pulumi.<stack>.yaml` for any backend, and an existing `encryptionsalt` is preserved when the file is regenerated. `WithConfig(key, value, secret: true)` never writes the value to the generated file: after the stack is selected/created (provision, deploy, destroy and preview steps) the pipeline runs `pulumi config set --secret key` with the value on stdin, so Pulumi stores it encrypted with the stack's secrets provider (only during `aspire deploy`/`destroy`, so the stack file from a plain `aspire publish` has no secrets; values are passed as-is, including trailing newlines; stack-file config overrides ESC `pulumiConfig`; re-applied each time the file is regenerated; with the passphrase provider `PULUMI_CONFIG_PASSPHRASE` must be set). `WithProviderConfig(provider, key, value, secret: false)` is shorthand that sets `<provider>:<key>`.

## Region and Azure sign-in

Resources go to **East US** unless you say otherwise, and most can't be moved later, so set the region before the first deploy. The generated program has a `location` config value with the default `eastus`. Change it in one of these ways:

- on the stack: `builder.AddPulumiStack("my-app", "dev").WithConfig("location", "westus3")`;
- in the ESC environment `<project>/<stack>`, under `values` > `pulumiConfig`: `<project>:location: westus3`, where `<project>` is the stack's name in the AppHost (`my-app`) or the one given to `WithProjectName`. ESC needs Pulumi Cloud, the first deploy creates a missing environment empty, so create it beforehand, and `WithConfig` wins over it. `WithConfig` is the simpler way;
- for one resource: `WithLocation("westus3")`.

`azure-native:location` has no effect on the resources these packages create. With a private endpoint on a Container Apps environment, also call `WithLocation` on the environment before `AddPrivateEndpoint` when the location comes from ESC or there are several environments: the private DNS zone has the region in its name.

The [azure-native provider](https://www.pulumi.com/registry/packages/azure-native/installation-configuration/) signs in to Azure. Locally, run `az login` and it uses the CLI's current subscription (`az account set` changes it). In CI, use OpenID Connect (`ARM_USE_OIDC=true`) or a service principal (`ARM_CLIENT_SECRET`), in both cases with `ARM_CLIENT_ID`, `ARM_TENANT_ID` and `ARM_SUBSCRIPTION_ID` (outside GitHub Actions, OpenID Connect also needs `ARM_OIDC_TOKEN` or `ARM_OIDC_TOKEN_FILE_PATH`). Those sign in the provider only. Pushing images runs `az acr login`, so CI needs an Azure CLI login (such as the `azure/login` action) as well.

## Unique Azure names

Some Azure names (storage accounts, container registries, Cosmos DB accounts and others) are shared by all of Azure.
`WithUniqueNames("contoso")` on the stack adds a short hash of the value to those names. Set it before the first deployment,
because changing it replaces the resources. See [naming](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Provider versions

The generated program names the provider versions the packages are tested with (azure-native 3.32.2, azuread 6.11.4, kubernetes 4.35.2), as the `version` option of every resource and function call, so each machine deploys with the same ones. Pulumi downloads a missing plugin itself. Use another version with `WithProviderVersion("azure-native", "3.x.y")` on the stack, or pass null to write none, which leaves the choice to Pulumi. An existing stack moves to the pinned version on its next deploy: the provision step moves its apps to the new provider without changing them, and the deploy step then updates them. With no version written, Pulumi asks the GitHub API for the newest release of a missing plugin, which limits anonymous calls, so set `GITHUB_TOKEN` in CI.

## Run mode

`aspire run` does not provision anything or read a deployed stack, so a value that comes from a stack output, such as a connection string, is not there. Referencing it fails with `Pulumi project for '<stack>' has not been generated yet`, even after `aspire deploy`, and `AsExisting` / `PublishAsExisting` do not change that. These work locally:

- `RunAsEmulator`: Cosmos DB, Storage, Service Bus and App Configuration;
- `RunAsContainer`: PostgreSQL and Redis;
- [`RunAsExisting`](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/#runasexisting): Key Vault, Storage, Service Bus, Event Hubs, Cosmos DB, SQL, PostgreSQL, Azure Cache for Redis, App Configuration, AI Search, SignalR and Web PubSub;
- `RunAsFoundryLocal`: Foundry;
- Entra ID registrations, which take their IDs from configuration or from `AsExistingApplication`.

For any other resource, pass the value only when publishing.

When the AppHost runs locally (`aspire start` / F5), deploy-only resources with no local counterpart (the Pulumi stack, resource groups, container registry, Container Apps and App Service environments, sandbox groups, Entra ID registrations, user-assigned identities, Log Analytics workspaces, Application Insights, and AKS and network resources) are hidden from the dashboard and `aspire describe`. They remain in the model for `aspire publish` / `aspire deploy`. Resources with a local emulator (Cosmos DB, Storage, Service Bus) stay visible. To hide your own deploy-only resource the same way, call `HideInRunMode()` on its builder.

## Secrets provider

A new stack is encrypted with Pulumi's default secrets provider: Pulumi Cloud's own key, or a passphrase (`PULUMI_CONFIG_PASSPHRASE`) with a self-managed backend. `WithSecretsProvider` picks another one, such as an Azure Key Vault key for state kept in Blob Storage:

```csharp
builder.AddPulumiStack("my-app", "prod")
    .WithLocalBackend("azblob://pulumi-state?storage_account=mystorage")
    .WithSecretsProvider("azurekeyvault://my-vault.vault.azure.net/keys/pulumi");
```

It takes `azurekeyvault://`, `awskms://`, `gcpkms://` and `hashivault://` key URLs, `passphrase` and `default`, and is passed to `pulumi stack select --create --secrets-provider`, so it only applies when the stack is created. The key must exist, and whoever deploys needs access to it (for Key Vault, permission to encrypt and decrypt with the key; the Pulumi CLI signs in to it separately from the Azure provider). See [Pulumi's secrets providers](https://www.pulumi.com/docs/iac/concepts/secrets/secrets-providers/).

A stack that already exists keeps the provider in its state. A different `WithSecretsProvider` value is logged as a warning; change the provider with `pulumi stack change-secrets-provider`. The provider's settings (`secretsprovider`, `encryptedkey` or `encryptionsalt`) live in `Pulumi.<stack>.yaml`; `aspire deploy`, `destroy` and the preview step always take them from the state, so a new output folder (as in CI) has them, also for a stack made by hand and without `WithSecretsProvider`, and a kept file with old settings doesn't move a stack back after `pulumi stack change-secrets-provider`. They fail before setting a secret if `WithSecretsProvider` names a key and neither the state nor the file has settings. A stack encrypted with a key doesn't need `PULUMI_CONFIG_PASSPHRASE`.

## Preview changes

```bash
aspire do pulumi-preview-my-app
```

generates the project, sets the secret config and runs `pulumi preview --diff` for one stack. It isn't part of `aspire deploy`. It creates no stack, ESC environment or backend directory and doesn't update the state (Pulumi Cloud records the preview in the stack's history, and opening an empty `file://` backend writes its metadata files). It writes the project and `Pulumi.<stack>.yaml` to the output folder, as `aspire publish` does.

- A stack that doesn't exist yet is previewed against a temporary, empty local backend, so everything shows as new. ESC environments are not applied then, so config that only they hold is missing. A program that reads another stack can't be previewed this way, and the step says so.
- No images are built or pushed. A deployment tags images anew each time, so every app that is built shows an image change, and the tag in the preview is not the one a deployment will use.
- Settings that can't be resolved yet, such as an output of a resource the next deployment creates, are left out and logged as warnings; the preview may show them as removed.
- A resource that a deployment only drops from the state, because another one has taken over its Azure object (such as the API Management service policy of a stack made by an earlier version), shows as a delete. The step logs a warning that names it.
- Only the Pulumi program is compared, in one pass. What the pipeline does in other steps (such as sandboxes or Foundry prompt agents) is not shown.
- The Azure provider still needs a [sign-in](#region-and-azure-sign-in).

## How `aspire deploy` orders things

Each stack contributes `pulumi-publish` → `pulumi-provision` → `pulumi-deploy` steps. The generated program is split in two halves: **app resources** (container apps, web apps, Kubernetes workloads) and **infrastructure** (everything else).

1. `pulumi-provision` runs `pulumi up --target` for all infrastructure, so the outputs that apps consume (endpoints, hosts, ...) exist. Resources that are in the stack's state but no longer in the model (removed or renamed between deploys) are targeted too, so Pulumi can delete them instead of aborting with "will be destroyed but was not specified in --target list". Removed workloads (container apps and jobs, web apps, and Kubernetes workloads with their services and configuration) are left in place by this pass, so that what read them is updated before the deploy pass deletes them. One that depends on a removed resource of another kind, that something else takes the name of, or that mounts a volume that stays, is still deleted here, as is every other removed resource. On App Service an update is accepted before the new container serves, so [remove the reference in an earlier deploy](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.AppService#features) if calls to a removed app must not fail.
2. Images are built and pushed to the registry created in step 1.
3. `pulumi-deploy` regenerates the program, now that the outputs resolve, and runs the full `pulumi up` to create the apps.

Either pass is run again, 30 seconds later and up to 10 times, when `pulumi up` fails with an error that a resource package has marked as passing by itself (`program.RetryUpOn("<text of the error>")`), such as Foundry refusing a Key Vault before a new role assignment takes effect.

Cancelling a step (Ctrl+C or a cancellation token) interrupts the running `pulumi`, which cancels the update after the operations in flight and releases the stack lock. If it is still running after two minutes it is killed with its child processes. On Windows it can only be interrupted by Ctrl+C in a shared console; other cancellations kill it at once. A killed update can leave the stack locked: run `pulumi cancel` to unlock it.

Until a resource exists, a stack output that reads it counts as not available, whether the Pulumi CLI records it as `null` or (3.277.0) as its "unknown" placeholder GUID, so the placeholder is never passed to an app as a value.

### Secret outputs

A reference to a secret stack output (such as the PostgreSQL password connection string) resolves to its real value. That value is not written to `Pulumi.yaml`: the program declares a secret config key (`aspireSecret…`) in its place, and `pulumi-provision`, `pulumi-deploy`, `pulumi-destroy` and `pulumi-preview` set it with `pulumi config set --secret` (on stdin), so `Pulumi.<stack>.yaml` holds it encrypted. This covers the environment variables of Container Apps, App Service and AKS workloads, including values composed from a secret. `aspire publish` sets no config, so to run `pulumi up` on a published project by hand, set those keys first.

### Secret parameters

A secret parameter (`AddParameter(..., secret: true)`, including a connection string parameter) used in an environment variable of a Container Apps, App Service or AKS workload is passed the same way, as encrypted stack config. This includes values composed from one, such as a `ReferenceExpression` or a connection string, and a value an environment callback builds from the parameter's value. Container Apps store it as an app secret and AKS in the Kubernetes `Secret`. Because these are stored in `Pulumi.<stack>.yaml`, deploying a stack with them needs its secrets provider (for example `PULUMI_CONFIG_PASSPHRASE` with a local backend).

The value is recognized from how the expression is composed, or by finding the parameter's value in the result (as a substring from 8 characters, otherwise only as the whole value). A value the callback reads and then encodes or slices is not recognized. In a Container Apps value that also reads an endpoint of the environment, such as `ReferenceExpression.Create($"{api.GetEndpoint("http")}?code={key}")`, only the secret parts become config, so the endpoint is still filled in by Pulumi.

A secret API Management named value (`AddSecretNamedValue`, or `AddNamedValue` with `secret: true`) is passed the same way.

A custom contributor passes a secret value with `program.AddSecretValue(name, value)`, which returns the `${key}` expression to use; `PulumiSecretScope` tells whether a value it resolved read a secret output:

```csharp
using var scope = PulumiSecretScope.Begin();
var value = await reference.GetValueAsync(cancellationToken);
var property = scope.ReadSecret ? program.AddSecretValue("myApiKey", value!) : value;
```

As a safety net, generation fails instead of writing the file if a program still holds a secret output of 8 or more characters verbatim (for example one from another stack used in a Web PubSub event handler URL). An encoded or sliced copy is not detected, so use `AddSecretValue`. The safety net covers secret outputs only: a secret parameter used somewhere other than an environment variable or a named value (such as a Web PubSub event handler URL or a `ConfigureInfrastructure` callback) is written as text. A contributor that resolves environment values itself can ask `program.HoldsSecretParameter(value, resolved)`.

Infrastructure that (transitively) references an app, such as an API Management backend whose URL is a container app's ingress FQDN and the API policy ordered after that backend, belongs to the app half: it is neither targeted nor part of the program the provision step runs, and is created by `pulumi-deploy` together with the app. (Pulumi YAML evaluates untargeted resources too, and on older CLI versions a nested property of an app that does not exist yet is nil, so leaving it untargeted alone would fail the first deploy.) On a redeploy those resources are already in state, and Pulumi refuses to delete a resource that is missing from the program but not targeted, so the provision step reads the stack state and targets them, and they are updated in place. A resource or app that is in state and now depends on an app missing from it (a newly added app, or one whose type changed) is kept as it is, and `pulumi-deploy` applies the change. Apps are not targeted; the provision program orders each after what it depended on before, since Pulumi otherwise can fail with `Duplicate resource URN`. Only an app for which that is no longer possible, or one whose replaced copy is still to be deleted (which also retries its rollout if that had failed), is targeted, with its changes ignored. An app whose last rollout failed is not targeted for its order: what it used to depend on and now reads it is kept as it is until `pulumi-deploy`. One case needs a second run: when the same deploy also replaces something such a resource depends on, and Pulumi has to recreate it with a secret input that reads the new app, the provision step fails and the next `aspire deploy` recreates it. `aspire publish` always writes the full program.

To add an Azure resource that has no package, use [`AddPulumiInfrastructure`](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/custom-infrastructure/); no class is needed.

For integration authors: contributors run in model order, so a contributor that needs an output another one declares registers `program.OnCompleted(...)`; the pipeline calls `program.Complete()` after the last contributor. `PulumiOutputReference.OutputName` gives the output's name. Implement `IPulumiStackBound` (instead of only `IPulumiProgramContributor`) to have an unbound resource bound to the only stack when the AppHost starts, and create its references with `new PulumiOutputReference(this, outputName)`, which looks the stack up when it is used.

When a resource in stack *S* references or waits for a resource in stack *T*, *S*'s provision step automatically depends on *T*'s deploy step. `DependsOnStack` is only needed for dependencies Aspire cannot see.

`aspire destroy` (or `aspire do destroy`) destroys a stack before the stacks it depends on, and skips a stack that was never created. `aspire do pulumi-destroy-<name>`, or a step of your own that depends on `destroy`, adds no ordering. Entra ID sometimes refuses a delete for a moment (`Directory_ConcurrencyViolation`, `Request_ResourceNotFound`); the destroy step then runs `pulumi destroy` again, up to 5 times, 15 seconds apart.

### Settings that can't be resolved

In the first pass (and in `aspire publish`) stack outputs don't exist yet, so environment variables that read one are left out of the program. When `pulumi-deploy` generates it again, a variable that still has no value fails the step before anything is deployed, with the variable and the resource in the message: a misspelled output, a missing `PULUMI_CONFIG_PASSPHRASE`, or a backend that takes more than 10 seconds to answer. Two cases are only logged as a warning, and the app is deployed without the variable:

- An output that depends on an app that isn't deployed yet. The next `aspire deploy` sets it.
- An endpoint the app's compute environment has no address for, such as one of an app in another environment.

## Learn more

- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
