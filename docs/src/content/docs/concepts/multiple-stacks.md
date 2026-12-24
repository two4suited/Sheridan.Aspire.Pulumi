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

// A group is in one stack, like the resources in it.
var rg = builder.AddPulumiAzureResourceGroup("shared").WithPulumiStack(azureStack);
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg)
    .WithPulumiStack(azureStack);
```

- With more than one stack in the model, every stack-bound resource must call `.WithPulumiStack(...)` explicitly; otherwise generation fails and names the resource. With a single stack, unbound resources belong to it.
- `.WithProjectName(...)` groups several stacks under one Pulumi project in the backend (here `my-org/my-app/identity-dev` and `my-org/my-app/azure-dev`, so stack names must differ); it defaults to the Aspire resource name.
- `.DependsOnStack(...)` makes `aspire deploy` fully deploy the dependency before provisioning this stack. At publish it links the two stacks, so what one may read of the other is resolved; publishing either then also runs the other's resources, and fails if they fail. References between resources in different stacks create the same ordering automatically.
- `aspire destroy` runs in the reverse order: a stack is destroyed before the stacks it depends on, and a stack that was never created is skipped with a warning. Running one stack's step by name (`aspire do pulumi-destroy-<name>`) destroys only that stack, so destroy the stacks that depend on it first. A step of your own that depends on `destroy` adds no ordering either.
- Data and network resources can be in other stacks than the apps:
  - A role assignment for a compute environment's identity (storage, Key Vault, Cosmos DB and so on) is made in the environment's stack, which reads the resource from its stack with a `StackReference`.
  - An environment can use a delegated subnet of a virtual network in another stack.
  - The stack that owns the resource or the network is deployed first and destroyed last. Both stacks must use the same Pulumi backend, and the same Azure subscription.
- Anything else that reads another stack's resources, such as the database users of Azure SQL or a Front Door origin for an app, has to stay in one stack. `aspire publish` fails and names what has to move.

## Overriding stack names

`Pulumi:Stack` (or `Pulumi__Stack`) renames every stack of the AppHost, so it doesn't fit stacks that share a project. Override those one by one with `Pulumi:Stacks:<name>`, where `<name>` is the name passed to `AddPulumiStack`:

```bash
aspire deploy -- --Pulumi:Stacks:my-app-identity=identity-qa --Pulumi:Stacks:my-app=azure-qa
```

`aspire destroy` does not take arguments after `--`, so pass these as environment variables there (`Pulumi__Stacks__my-app=azure-qa`; a name with a hyphen needs `env`, as in `env "Pulumi__Stacks__my-app=azure-qa" aspire destroy`). To destroy one stack only, `aspire do pulumi-destroy-<name>` takes arguments after `--`; destroy the stacks that depend on it first.

`Pulumi:Stacks:<name>` wins over `Pulumi:Stack`. When two stacks resolve to the same backend, organization, project and stack name, `aspire publish`, `deploy` and `destroy` fail before they run Pulumi, because each stack would delete the other's resources.
