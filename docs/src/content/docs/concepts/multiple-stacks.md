---
title: Multiple stacks
description: Split resources across Pulumi stacks with ordered deploys.
sidebar:
  order: 2
---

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

var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env")
    .WithPulumiStack(azureStack);
```

- With more than one stack in the model, every stack-bound resource must call `.WithPulumiStack(...)` explicitly; otherwise generation fails and names the resource. With a single stack, unbound resources belong to it.
- `.WithProjectName(...)` groups several stacks under one Pulumi project in the backend (here `my-org/my-app/identity-dev` and `my-org/my-app/azure-dev`, so stack names must differ); it defaults to the Aspire resource name.
- `.DependsOnStack(...)` makes `aspire deploy` fully deploy the dependency before provisioning this stack. It only orders the provision, deploy and destroy steps and has no effect on `aspire publish`. References between resources in different stacks create the same ordering automatically.
- `aspire destroy` runs in the reverse order: a stack is destroyed before the stacks it depends on, and a stack that was never created is skipped with a warning. Running one stack's step by name (`aspire do pulumi-destroy-<name>`) destroys only that stack, so destroy the stacks that depend on it first. A step of your own that depends on `destroy` adds no ordering either.
- A Pulumi program cannot read another stack's resources. Keep a resource that needs a role for an app's identity (storage, Key Vault, a database and so on) in the stack of the compute environment that runs the app, and a delegated subnet's virtual network in the stack of its environment. `aspire publish` fails otherwise and names what has to move.

## Overriding stack names

`Pulumi:Stack` (or `Pulumi__Stack`) renames every stack of the AppHost, so it doesn't fit stacks that share a project. Override those one by one with `Pulumi:Stacks:<name>`, where `<name>` is the name passed to `AddPulumiStack`:

```bash
aspire deploy -- --Pulumi:Stacks:my-app-identity=identity-qa --Pulumi:Stacks:my-app=azure-qa
```

`Pulumi:Stacks:<name>` wins over `Pulumi:Stack`. When two stacks resolve to the same backend, organization, project and stack name, `aspire publish`, `deploy` and `destroy` fail before they run Pulumi, because each stack would delete the other's resources.
