---
title: "0003 - User-assigned identity federated credentials (issue #277)"
---

Status: accepted. This records how `WithFederatedCredential` on `AddPulumiAzureUserAssignedIdentity` differs from Aspire's method of the same name ([microsoft/aspire#23281](https://github.com/microsoft/aspire/pull/23281)).

## Implemented

`WithFederatedCredential(name, issuer, subject, audience)` on a Pulumi user-assigned identity. Issuer and subject may be strings, parameters or reference expressions. Several credentials on one identity are chained with `dependsOn`. Secret parameters stay in encrypted stack config.

## Decisions

- **Default audience:** Pulumi YAML has no `environment().name`. The omitted audience is chosen from `azure-native:environment` stack config or `ARM_ENVIRONMENT`, using the same names azure-native accepts (`public`/`AzureCloud`, `usgovernment`/`AzureUSGovernment`, `china`/`AzureChinaCloud`). Any other value fails and asks for an explicit audience. A cloud set only in an ESC environment is not visible at publish time, so the audience must be passed explicitly in that case.
- **Existing identities:** not supported. This package has no `AsExisting` mode for user-assigned identities, so credentials are only emitted for identities the same program creates.
- **Names:** unlike upstream, the credential name is validated in the AppHost against `AzureNameKind.FederatedIdentityCredential`, and a duplicate name on the same identity is rejected.

## Not verified

Covered by unit tests of the emitted program. No `pulumi preview`/`up` against Azure, and no comparison with a released upstream `aspire publish`, because the Aspire package that contains the method is not released yet.
