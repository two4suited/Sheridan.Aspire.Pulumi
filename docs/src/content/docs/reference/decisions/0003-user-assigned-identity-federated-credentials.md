---
title: "0003 - User-assigned identity federated credentials (issue #277)"
---

Status: accepted. This records how `WithFederatedCredential` on `AddPulumiAzureUserAssignedIdentity` differs from Aspire's method of the same name ([microsoft/aspire#23281](https://github.com/microsoft/aspire/pull/23281)).

## Implemented

`WithFederatedCredential(name, issuer, subject, audience)` on a Pulumi user-assigned identity. Issuer and subject may be strings, parameters or reference expressions. Several credentials on one identity are chained with `dependsOn`. Secret parameters stay in encrypted stack config.

## Decisions

- **Default audience:** Pulumi YAML has no `environment().name`. The omitted audience is chosen from `azure-native:environment` stack config, then `ARM_ENVIRONMENT`, then `AZURE_ENVIRONMENT`, using the aliases azure-native `FromName` accepts (`public`/`AzureCloud`, `usgov`/`usgovernment`/`AzureUSGovernment`/`AzureUSGovernmentCloud`/`usgovernmentl4`, `china`/`AzureChinaCloud`). Any other value fails and asks for an explicit audience. When none of those settings is set, the public audience is written. A cloud chosen only by the Azure CLI, a metadata host, or an ESC environment is not visible at publish time, so the audience must be passed explicitly in those cases.
- **Existing identities:** supported since 3.8.0. With `AsExisting` the identity is looked up (`getUserAssignedIdentity`), and the credentials are resources of this program in the existing identity's resource group.
- **Names:** unlike upstream, the credential name is validated in the AppHost against `AzureNameKind.FederatedIdentityCredential`, and a duplicate name on the same identity is rejected.

## Verified on Azure

On 2026-12-23, with package 3.9.0 in `westus2`:

- Three credentials on one identity were created in order, without the concurrent-write error.
- Issuer and subject given as strings, as parameters (one of them secret) and as a reference expression that reads an output of the same stack. Azure showed the expected issuer and subject on each.
- The default and an explicit audience.
- A GitHub Actions job signed in as the identity through OIDC and got a token.
- A second deploy changed nothing, removing one credential deleted only that one, and destroy removed everything.

## Not verified

- The US Government and China audiences: no subscription in those clouds was available. They are covered only by unit tests of the emitted program.
- A comparison with a released upstream `aspire publish`: the Aspire package that contains the method is not released yet.
