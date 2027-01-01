---
title: Release notes
description: What changed in each Sheridan.Aspire.Pulumi release.
---

Notes for each tagged release, newest first. They are added automatically by the
[Release notes workflow](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/.github/workflows/release-notes.yml)
after a `vX.Y.Z` tag has been published. Packages are on
[nuget.org](https://www.nuget.org/profiles/two4suited).

<!-- releases:start -->

## v5.1.2

_2027-01-01_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v5.1.2)

<!-- Release notes generated using configuration in .github/release.yml at v5.1.2 -->

#### What's Changed
* Link to the Sheridan.Aspire.Platform documentation site by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/645
* Restyle the documentation site in ink and amber by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/646
* Bump the docs group in /docs with 2 updates by @dependabot[bot] in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/647
* Bump Azure.Core from 1.63.0 to 1.65.1 by @dependabot[bot] in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/649
* Bump Azure.Containers.ContainerRegistry from 1.2.0 to 1.4.0 by @dependabot[bot] in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/648
* Bump Azure.Data.AppConfiguration from 1.11.0 to 1.11.2 by @dependabot[bot] in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/650
* Bump Azure.Monitor.OpenTelemetry.AspNetCore from 1.3.0 to 1.6.0 by @dependabot[bot] in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/651
* Bump Azure.Storage.Files.DataLake from 12.25.0 to 12.28.1 by @dependabot[bot] in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/652

#### New Contributors
* @dependabot[bot] made their first contribution in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/647

**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v5.1.1...v5.1.2


## v5.1.1

_2026-12-25_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v5.1.1)

#### Before you upgrade

No API was removed or changed. These things behave differently:

- **Bing grounding connections** (`AddBingGroundingConnection`, or `WithReference(bingResourceId, apiKey)` on a Bing grounding tool) are now made on the Foundry project. Up to 5.1.0 they were made on the account, where every call that used them failed. If a stack already has the account connection, deploys fail with `cannot create already existing resource` until you delete that connection from the account (in Azure, not from the Pulumi state). Then deploy again.
- **The Bing API key** is now taken from the parameter's value. Up to 5.1.0 only the secret config entry named after the parameter was read, so a deploy without that entry failed with `missing configuration value`. The entry is still read when the parameter has no value; when there are both, the parameter's value now wins, so check that it is the current key.
- **`aspire destroy`** runs `pulumi destroy` again when Entra ID refuses a delete for a moment (`Directory_ConcurrencyViolation`, `Request_ResourceNotFound`), up to 5 times.

To change the connector of a Connector Namespace connection, give the connection a new Azure name: see the [package README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.ConnectorNamespace#changing-a-connections-connector).

<!-- Release notes generated using configuration in .github/release.yml at v5.1.1 -->

#### What's Changed
* e2e: Entra ID user sign-in, admin consent and app role assignment by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/637
* Fix Bing grounding: pass the API key and connect it on the project by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/641
* Retry destroy on transient Entra ID errors; document connector changes by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/642


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v5.1.0...v5.1.1


## v5.1.0

_2026-12-25_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v5.1.0)

#### Before you upgrade

No API was removed or changed. These things behave differently:

- **Network security perimeter taken with `AsExisting`.** The deployment now makes a profile of its own for its access rules and associations. In 5.0.0 it declared `defaultProfile`, which failed if the perimeter already had one. If 5.0.0 did create `defaultProfile` for your stack, the next deploy replaces it: Pulumi deletes the stack's access rules and that profile first, then creates the new profile and the rules, and moves the associations to it. The rules are missing in between, and Azure may refuse to delete a profile that is still in use; this has not been tried on Azure. To keep `defaultProfile` on such a stack, add `.ConfigureInfrastructure(infra => infra.Profile.Set("profileName", "defaultProfile"))` to the perimeter before the first deploy with 5.1.0 and leave it there. Check with `pulumi preview` that nothing is replaced.
- **App Service and hyphens in setting names.** Azure refuses a site with a hyphen in an app setting's name. A connection string named with one (`my-db`) is now set only as `ConnectionStrings__my_db`, which the Aspire client integrations read; your own code has to read `my_db`. Any other such setting, such as one from `WithReference` to an app named `api-service`, now fails at publish and names the setting. Name the referenced app without hyphens, or pass the value under your own name with `WithEnvironment`.
- **Sandboxes.** Cleanup now also deletes sandboxes that Azure has suspended; 5.0.0 left them behind. A port that can't be removed is logged as a warning.

Also new: Container Apps jobs that events start, with `PublishAsEventTriggeredPulumiContainerAppJob`.

<!-- Release notes generated using configuration in .github/release.yml at v5.1.0 -->

#### What's Changed
* Add event-triggered Container Apps jobs by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/626
* App Service: handle setting names with a hyphen before deploy by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/630
* Fix AsExisting perimeter profile, suspended sandbox cleanup and a flaky test by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/631
* e2e: test apps for AKS containers and the azuread package by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/632
* e2e: test app for existing resources, and the latest Azure results by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/633


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v5.0.0...v5.1.0


## v5.0.0

_2026-12-25_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v5.0.0)

#### Before you upgrade

Update the packages, then run `aspire do pulumi-preview-<name>` (the name given to `AddPulumiStack`) before you deploy. A clean preview is not an all-clear: it compares only the Pulumi program, so read the points that apply to you.

* **Connector namespace:** the first deploy over an existing one fails with "cannot create already existing resource". Delete the old gateway, then deploy. On an existing gateway, delete only the connections and MCP configs you declare without `AsExisting`. Connections need consent again, and a recreated gateway has a new principal ID, so grant roles assigned outside the stack again. In `ConfigureInfrastructure`, `Deployment` and `TemplateResources` are gone and `Gateway` is now a `PulumiResourceNode`. See the [package README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/src/Sheridan.Aspire.Pulumi.Azure.ConnectorNamespace/README.md).
* **Sandboxes (security fix):** new sandboxes can no longer sign in as the group's system-assigned identity, its image-pull identity, or another workload's identity that they did not name with `WithSandboxIdentity`. Running sandboxes keep the old access until the next `aspire deploy` replaces them. On an `AsExisting` group, identities the AppHost doesn't know of stay available.
* **`AsExisting` and `PublishAsExisting`** are now one shared set of methods in the `Aspire.Hosting` namespace. AppHost calls normally compile unchanged; a file without `using Aspire.Hosting` needs it. A library built against 4.x has to be recompiled (also for `RunAsExisting` on Storage and Service Bus), and static calls such as `AzureStorageExtensions.AsExisting(...)` need editing.
* **AKS with `WithContainerInsights`:** it now uses managed identity authentication, and container logs go to `ContainerLogV2`, so move queries and alerts that read `ContainerLog`. The deployer must be able to create a data collection rule and its association. If you moved the cluster to managed identity by hand, remove the existing `ContainerInsightsExtension` association first.
* **AKS ingress with TLS:** the hosts of `WithPath(host, ...)` are now in the TLS section, so the certificate must cover them.
* **App Service with the dashboard on (the default):** web apps move to site containers with a telemetry sidecar and restart. The deployer must be able to assign `Website Contributor`, and a failed upgrade can leave an app down until a deploy succeeds. See the [package README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/src/Sheridan.Aspire.Pulumi.Azure.AppService/README.md).
* **Container Apps private endpoints:** a private DNS zone that was named for the wrong region is replaced, with its links and DNS zone group. If you made the correct zone by hand, see the [package README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/src/Sheridan.Aspire.Pulumi.Azure.AppContainers/README.md) first.

<!-- Release notes generated using configuration in .github/release.yml at v5.0.0 -->

#### What's Changed
* e2e: virtual network, private endpoints and network security perimeter by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/550
* e2e: deploy from CI with OpenID Connect by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/587
* e2e: messaging options and Functions scaling; fix a Basic Event Hubs deploy by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/589
* Test Front Door and API Management; fix what they found by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/579
* e2e: how the data stacks were destroyed by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/595
* Delete a removed app after the apps that read it are updated by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/593
* e2e: Container Apps, Key Vault, App Configuration and Entra ID cases by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/568
* e2e: result of the deploy from CI by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/596
* e2e: private network app with data behind private endpoints by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/592
* Azure test runs for Search, Kusto, OpenAI, Connectors, Foundry and Sandboxes, with fixes by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/591
* e2e: Front Door destroy results by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/597
* Fix the provision pass failing on rare redeploys (#447) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/598
* Foundry: retry pulumi up while the Key Vault role takes effect (#594) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/599
* Pin Azure.Functions.Sdk in global.json (#510) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/600
* WithContainerInsights: use managed identity authentication (#544) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/601
* Add a preview step and WithSecretsProvider (#398, #410) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/602
* AsExisting on every resource, parameter overloads and RunAsExisting (#535, #395, #421) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/603
* Add AddPulumiInfrastructure and GetOutput (#411) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/604
* Local runs: Azure SQL RunAsContainer and emulators for Event Hubs, SignalR, Web PubSub (#396, #418) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/607
* Private DNS: opt-in zones per network, and the Container Apps region (#435, #423) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/608
* API Management: allow a private endpoint with outbound integration (#605) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/616
* Foundry: deploy agents after pulumi up, and wait longer for the project (#606) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/617
* e2e: AKS with a shared Log Analytics workspace and a cert-manager certificate by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/612
* Fix Foundry capability host, account name and AI Search options; ingress TLS path hosts by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/619
* Connector namespace: create each resource with Pulumi so destroy deletes it (#584) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/618
* e2e: results of the never-deployed option runs by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/621
* App Service: send dashboard telemetry through the sidecar (#590) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/620


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v4.0.1...v5.0.0


## v4.0.1

_2026-12-25_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v4.0.1)

<!-- Release notes generated using configuration in .github/release.yml at v4.0.1 -->

#### What's Changed
* e2e: test app for SQL, Event Hubs, SignalR and Web PubSub by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/523
* Test the web app on App Service and AKS by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/525
* Delete the release-notes branch after its PR merges by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/526
* Warn when App Service makes an internal app public, and record the App Service and AKS runs by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/529
* Test Functions with databases and Event Hubs, on Container Apps, App Service and AKS by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/530
* App Service: leave out Aspire client settings with names over 100 characters by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/532
* App Service: deploy a Functions project as a function app, running as root by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/534
* e2e: several stacks, existing resources, deploy options; Functions results by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/536
* e2e: Functions host storage and scale cases by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/537
* e2e: private endpoints and PostgreSQL password for the Functions app by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/538
* e2e: Functions host storage and scale results by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/540
* e2e: App Service options test app; no false arguments warning for .NET projects by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/546
* Test deploy options; document destroying a chosen stack by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/545
* Fix redeploys failing on azureApiVersion; test web app redeploys by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/560
* e2e: data resource options; fix registry roles, parallel registry logins and existing SQL firewall rule by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/569
* e2e: results for private endpoints, PostgreSQL password and several stacks by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/572
* Fix local runs with RunAsExisting; results of the AsExisting Azure test by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/571
* PostgreSQL: let aspire destroy remove the Entra administrator by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/552
* Apply ConfigureInfrastructure on resource groups and identities; e2e tests for identities and telemetry by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/547


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v4.0.0...v4.0.1


## v4.0.0

_2026-12-24_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v4.0.0)

#### Before you upgrade

**Read [Resource groups](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/resource-groups/#upgrading-a-deployed-app-from-v3) before upgrading a deployed app.** Moving a resource to another group replaces it and loses its data. Run `pulumi preview` first. This release was checked by comparing generated programs, not by deploying to Azure.

* **Every `AddPulumiX` that provisions an Azure resource takes its resource group,** right after the name. No package creates one. To keep a deployed app as it is, declare each old group as `AddPulumiAzureResourceGroup("<resource name>-rg")`; some cases need more, which the page lists.
* **`WithExistingResourceGroup`** is now `AddPulumiAzureResourceGroup(...).AsExisting("name")`. Don't use it to keep a group your stack already manages: Pulumi would delete that group.
* **Removed:** the `AddResourceGroup` program helper. Your own `PulumiAzureResource` types need a group (`AddPulumiAzureResource`).

<!-- Release notes generated using configuration in .github/release.yml at v4.0.0 -->

#### What's Changed
* Let the e2e test apps choose a region by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/514
* One resource group per e2e test app by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/517
* Require a resource group for every Azure resource by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/518


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.12.0...v4.0.0


## v3.12.0

_2026-12-24_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.12.0)

Apps using Sheridan.Aspire.Pulumi.Azure.Foundry move to Azure.AI.Projects 3.x, a major version of a transitive dependency. A toolbox that has an AI Search tool gets one new version on its next deploy.

<!-- Release notes generated using configuration in .github/release.yml at v3.12.0 -->

#### What's Changed
* Fix build warnings in src (CS9124, CS1734, CS0419) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/504
* Keep the ESC environment probe out of the deploy log by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/506
* Apply the open dependency updates by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/511


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.11.1...v3.12.0


## v3.11.1

_2026-12-23_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.11.1)

<!-- Release notes generated using configuration in .github/release.yml at v3.11.1 -->

#### What's Changed
* Fix blob uploads against the Storage emulator by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/494
* Add end-to-end test apps and runbook by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/495
* Fix the Service Bus emulator failing to start with entity properties or rules by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/497
* Add local end-to-end runs for five more resources by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/498
* Add local end-to-end runs for Functions, a web app and resources without an emulator by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/501


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.11.0...v3.11.1


## v3.11.0

_2026-12-23_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.11.0)

<!-- Release notes generated using configuration in .github/release.yml at v3.11.0 -->

#### What's Changed
* Assign roles and join subnets across Pulumi stacks (#412) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/449


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.10.2...v3.11.0


## v3.10.2

_2026-12-23_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.10.2)

<!-- Release notes generated using configuration in .github/release.yml at v3.10.2 -->

#### What's Changed
* Patch vulnerable transitive packages and add Dependabot (#399) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/439
* Stop redeploys failing or recreating apps in the provision pass (#425, #430) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/446


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.10.1...v3.10.2


## v3.10.1

_2026-12-23_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.10.1)

<!-- Release notes generated using configuration in .github/release.yml at v3.10.1 -->

#### What's Changed
* AsExisting's resource group wins; keep a literal $$ (#420, #414) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/436
* Ship XML documentation in the packages (#400) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/437


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.10.0...v3.10.1


## v3.10.0

_2026-12-23_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.10.0)

<!-- Release notes generated using configuration in .github/release.yml at v3.10.0 -->

#### Before you upgrade

Run `pulumi preview` first. This release was tested locally, not by deploying to Azure.

* **Provider versions:** the generated program now names the provider versions, azure-native 3.32.2, azuread 6.11.4 and kubernetes 4.35.2, so an existing stack moves to them on its next deploy, even from a newer version. The provision step moves its apps to the new provider without changing them, and the deploy step then updates them. Use `WithProviderVersion` to choose another version.
* **`Sheridan.Aspire.Pulumi.Provisioning`:** `AddClientConfig`, `AddUserAssignedIdentity` and `AddRoleAssignment` are no longer extension methods, so `program.X(...)` with only this namespace no longer compiles. With both this and the `Azure.Base` namespace imported, `program.AddUserAssignedIdentity(id, resourceGroup, location)` now binds to `Azure.Base` without a warning, so pass `${rg.name}` rather than the resource name `rg`. The `Azure.Base` `AddRoleAssignment` also takes another order: `(name, principalId, roleGuid, "${scopeResourceName.id}")`.
* **Azure OpenAI, Foundry and Search:** `WithReference` now also sets the connection property variables of the official integrations, such as `CHAT_URI`, so preview shows an update for apps that use them.
* **Azure SQL private endpoint:** before adding one to a server that is already deployed, delete the server's firewall rules and run `pulumi refresh`. See [the steps](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Sql#adding-an-endpoint-to-a-server-that-is-already-deployed).
* **Service Bus private endpoint:** it needs the Premium SKU, and Azure can't change a deployed Standard namespace to Premium in place.

#### What's Changed
* Skip CLI tests without Pulumi and drop the clashing PulumiProgram extensions by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/415
* Update the triage-issues copy by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/416
* Expose the upstream connection properties on Search, Azure OpenAI and Foundry by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/417
* Add PublishAsExisting to Event Hubs, SignalR and Web PubSub by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/419
* Document the region, Azure sign-in and the run mode limit by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/422
* Write the tested provider versions into generated programs by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/424
* Add WithUniqueNames for Azure names shared by everyone by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/426
* Private endpoints for Storage, Key Vault, Cosmos DB and Service Bus by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/427
* Destroy a stack before the stacks it depends on by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/428
* Private endpoints for nine more Azure resources by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/433
* Private endpoint for Azure SQL (#394) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/434


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.9.4...v3.10.0


## v3.9.4

_2026-12-23_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.9.4)

<!-- Release notes generated using configuration in .github/release.yml at v3.9.4 -->

#### Before you upgrade

Run `pulumi preview` first. This release was tested locally, not by deploying to Azure.

* **Application Insights:** an app that uses `WithReference` on Application Insights now receives `APPLICATIONINSIGHTS_CONNECTION_STRING` instead of `ConnectionStrings__<name>`, so code that calls `GetConnectionString("<name>")` must change. On an App Service environment with `WithAzureApplicationInsights`, an app that sets this variable keeps its own value.
* **Data protection:** .NET projects deployed as container apps now have `autoConfigureDataProtection` on, so preview shows an update for them.
* **Environment values (Container Apps, App Service):** a `${...}` in a value is now literal text. Use `WithReference` or an output reference to read a resource, and remove the extra `$` if you escaped a value as `$${...}`.
* **Several stacks:** publish now fails when a stack's program would read a resource of another stack. Put the two resources in the same stack. Such programs already failed at `pulumi up`.
* **Foundry model constants:** `CohereRerankV40Fast`, `GptChatLatest` and `MuseSpark13` now name a different version or model name, so preview shows a change for deployments that use them.

#### What's Changed
* Comment on issues with what is going on in the work by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/391
* Fix the v3.9.4 issues: Foundry models, sandbox endpoint errors, hidden resources by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/402
* Fix Application Insights variable and Container Apps data protection by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/404
* Run checks locally; skip Actions on the owner's pull requests by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/403
* Escape environment values and refuse programs that read another stack by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/413


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.9.3...v3.9.4


## v3.9.3

_2026-12-23_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.9.3)

#### Before you upgrade

Run `pulumi preview` first.

* **Private DNS zones:** the first (or only) virtual network's link is renamed from `<zone>VnetLink` to `<zone><network>VnetLink` without being replaced. Code that names it by id (`GetResource`, `DependsOn`) needs the new one, or use `infra.VirtualNetworkLink` / `VirtualNetworkLinks`.
* **Zones with several virtual networks:** don't change which network comes first in the deploy that upgrades from 3.9.2 or earlier, or it fails. After that deploy, the order no longer matters.
* **Foundry toolboxes with an AI Search tool** get a new version on the next deploy, because the tool's name is now sent.

This release was tested locally, not by deploying to Azure.

<!-- Release notes generated using configuration in .github/release.yml at v3.9.3 -->

#### What's Changed
* Fix the v3.9.3 issues: DNS link ids, existing connector gateway, search tool name, docs by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/388


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.9.2...v3.9.3


## v3.9.2

_2026-12-23_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.9.2)

#### Before you upgrade

Run `pulumi preview` first.

* **`WithRoleAssignments`** now applies without a reference in Key Vault, Event Hubs, Service Bus, Search, SignalR, Web PubSub, OpenAI and Foundry. If you granted that role by hand, remove it first, because Azure refuses a duplicate.
* **Entra `WithReference(entra, connectionName)`** on a container or other non-.NET resource now uses `connectionName` as the variable prefix instead of the registration's name. Update what the app reads, or pass `null` to keep the old names.

This release was tested locally, not by deploying to Azure.

<!-- Release notes generated using configuration in .github/release.yml at v3.9.2 -->

#### What's Changed
* Record the Azure verification of federated credentials by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/381
* Correct the region of the federated credential verification by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/384
* Fix the v3.9.2 issues: ignored roles, pulumi cancel and encoding, existing resources, Entra prefix by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/385


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.9.1...v3.9.2


## v3.9.1

_2026-12-23_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.9.1)

#### Before you upgrade

Run `pulumi preview` first. These can change an existing stack:

* **Front Door Private Link to Container Apps** now asks for the private endpoint in the environment's region, not Front Door's. If the two differ, the origin changes and you will probably have to approve the new connection on the environment; the origin may be unreachable until then.
* **App Configuration:** `WithRoleAssignments` now applies without a reference. If you granted that role by hand, remove it first, because Azure refuses a duplicate.
* **SQL elastic pools:** a pooled database now sends the pool's tier, not always General Purpose. General Purpose pools are unchanged.
* **`ConfigureInfrastructure`** collections (such as `Databases`, `Secrets`, `SecurityRules`) now hold only the children declared on that resource. They no longer include another resource's children, or most resources a callback added with `AddResource`; use `GetResources(type)` to reach those.
* **AKS:** `WithSystemNodePool(minCount: 0)` now throws.

This release was tested on the programs it generates, not by deploying to Azure.

<!-- Release notes generated using configuration in .github/release.yml at v3.9.1 -->

#### What's Changed
* Fix the v3.9.1 issues: overlay collections, pooled SQL, Front Door region, App Configuration roles, AKS system pool by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/379


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.9.0...v3.9.1


## v3.9.0

_2026-12-23_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.9.0)

#### Before you upgrade

Nothing is replaced just by upgrading, but the first deployment can change the following.

* **Key Vault `AddSecret`:** the parameter's value is now written to the vault, ahead of a config entry you set by hand. That includes a value you typed at an Aspire prompt and Aspire saved. Check that it's the value you want: apps that read the secret's URI move to the new version. Publishing now declares an `aspireSecret…` config key for it in place of the one named after the parameter, so to run `pulumi up` yourself, set it with `pulumi config set --secret`. A generated default must give the same value on every run.
* **`WithHelmValue`** is parsed like `helm --set`: double a backslash, and write `\{` and `\,` for a literal value that starts with `{`, which is otherwise a list. `null` and negative integers are typed, keys with `\.` or `[n]` now work, and bad syntax throws.
* **AKS gateway TLS:** the deployment creates a temporary self-signed certificate secret for cert-manager to replace, and needs `az` and `kubectl` to do it. An existing secret is left alone. The issuer annotation changes for an issuer name with capitals or other characters Kubernetes doesn't allow.
* **`Pulumi.yaml` values:** a setting whose key starts with `#` was silently dropped and now appears. `decimal`, `float` and the less common integer types were written as quoted text and are now numbers.
* **Private DNS zones:** one zone now serves several virtual networks. If you use this, keep the first network first when you add others: a change of order fails the deployment ([#376](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/376)).

This release was tested on the programs it generates, not by deploying to Azure or a cluster. Run `pulumi preview` on an existing stack first.

<!-- Release notes generated using configuration in .github/release.yml at v3.9.0 -->

#### What's Changed
* Fix the v3.9.0 issues: Key Vault secrets, gateway certificates, Helm values, private DNS zones and YAML by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/375


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.8.0...v3.9.0


## v3.8.0

_2026-12-22_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.8.0)

#### Before you upgrade

This release fixes many settings that were ignored, so expect changes in the first preview.

* **Resource group names:** `WithAzureName(AzureNameKind.ResourceGroup, ...)` without a suffix was ignored on a resource with its own group, and now applies. On an existing stack that replaces the group and everything in it, including data. Remove the call to keep the current group.
* **AKS with a node subnet:** the cluster identity now gets its role on that subnet, so the deploying identity must be allowed to assign roles there. Remove a role you granted by hand first, because Azure refuses a duplicate. Each hostname has its own HTTPS listener.
* **More new role assignments:** apps that reference a serverless SignalR service get *SignalR REST API Owner*, apps that use Key Vault `GetSecret` get the vault's default roles, and identities set with `WithSandboxIdentity` get the roles of the resources they reference. Remove the same roles granted by hand first.
* **PostgreSQL** with `WithPasswordAuthentication(user, password)` now uses the parameters' values. The password, and a login that is a secret parameter, override the stack's config entries; for other logins a value from ESC or `WithConfig` still wins. If the resulting login differs from the server's, Pulumi replaces the server and its data, so check it before deploying.
* **Network security groups:** generated rule priorities are 100 apart (the second rule moves from 110 to 200), which can change which rule wins. With more than 10 rules, the first update can fail on a temporary conflict; deploy again. A generated priority above 4096 throws; pass one yourself. Duplicate rule names, and `WithNetworkSecurityGroup` after the shorthand rules, throw. A NAT gateway without an address gets one.
* **Container Apps, AKS and App Service:** `WithHttpProbe` is applied (on App Service as the health check path), and Container Apps uses `WithReplicas`. On Container Apps and AKS, `HTTP_PORTS` lists the ports of all HTTP endpoints. App Service no longer gets `HTTPS_PORTS`. An environment variable that can't be resolved fails the deployment, except one that reads an app that isn't deployed yet or an endpoint in another environment: those are left out with a warning.
* **Functions:** `WithReference` to a Storage account or service, Service Bus, Event Hubs and Cosmos DB sets the trigger settings (`{name}__...`) instead of `ConnectionStrings__{name}`. The Aspire client integrations keep working; change code that reads `GetConnectionString(name)`.
* **Service Bus rules** use their correlation filter by default. Before, a rule without `FilterType` let every message through; set `FilterType = AzureServiceBusFilterType.SqlFilter` to keep that.
* **Web PubSub:** an event handler without a pattern receives all user events instead of none. A null or empty pattern throws.
* **Entra ID:** a scope of an existing application needs its real ID (`EntraIdScope.Id`).
* **AI Search** can be deployed; before, Pulumi rejected its hosting mode.
* **Generation now fails** for two resources with the same Pulumi id, parameters that share a config key, a secret parameter named `location`, Key Vault secret names that differ only in case or punctuation, and a `WithAzureName` that nothing uses.
* **For custom code:** assigning a different definition to an existing id in `PulumiProgram.Variables`, `Resources` or `Outputs` throws; use `Replace(id, definition)`. `AddResource` with an existing id throws. The types of these sections and the return type of Key Vault `GetSecret` changed, so recompile. `GetEndpointPropertyExpression` and `GetHostAddressExpression` of Container Apps and App Service environments return the deployed value, and throw when there is none.

See [Breaking changes](https://github.com/two4suited/Sheridan.Aspire.Pulumi#breaking-changes) for more. This release was tested on the programs it generates, not by deploying to Azure. Run `pulumi preview` on an existing stack first.

<!-- Release notes generated using configuration in .github/release.yml at v3.8.0 -->

#### What's Changed
* Release planned versions without asking, and correct the release notes steps by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/362
* Carry probes and replicas over, map App Service endpoints and fail on unresolved settings by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/363
* Fix Key Vault, Storage, Redis, PostgreSQL and App Configuration issues by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/364
* Fix networking, API Management and AKS issues by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/365
* Fix SignalR, Web PubSub and Entra ID issues, and support existing identities by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/366
* Fix Foundry connections and toolboxes, and sandbox roles and endpoints by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/367
* Reject colliding Pulumi ids and unused name overrides, and set Functions trigger settings by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/369
* Fix the release notes script, bot exclusion and docs concurrency by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/370
* Check generated programs against the azure-native schema and test each package by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/371


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.7.0...v3.8.0


## v3.7.0

_2026-12-22_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.7.0)

#### Before you upgrade

* **Replace secrets that earlier versions exposed.** API Management named values added with `secret: true` were written to `Pulumi.yaml` as plain text; replace any that were in a file you committed or shared. The access keys and connection strings that Cosmos DB and Redis write to Key Vault with `WithAccessKeyAuthentication()` were not marked secret, so regenerate those keys if others can read the stack's state.
* **API Management named values are now secret stack config**, so with a local backend set `PULUMI_CONFIG_PASSPHRASE`, and before running `pulumi up` on a published project by hand set each `aspireSecret…` key with `pulumi config set --secret`.
* **Two stacks of one AppHost can no longer resolve to the same Pulumi stack**, because each deploy deleted the other's resources. Publish, deploy and destroy now fail when both have the same organization, project and stack name, in code (as in the earlier Entra README sample) or through a `Pulumi:Stack` override. Give one another name in `AddPulumiStack`, or rename it with the new `Pulumi:Stacks:<name>`. A renamed stack starts empty, so its first deploy creates its resources again.
* **Containers with an existing image now run that image**, with their entrypoint and arguments on Container Apps and AKS. App Service ignores entrypoints and arguments, with a warning. Remove any workaround you added with `ConfigureInfrastructure`.
* **AKS: workloads now get the addresses of the workloads they reference**, over HTTP. Remove `services__...` variables you set by hand.
* **Event Hubs: the namespace connection string is now the bare endpoint.** Code that parsed `Endpoint=...` from it needs a change; hub and consumer group strings are the same as before.
* **Container Apps with `WithDelegatedSubnet`:** the subnet is now delegated to `Microsoft.App/environments`. A subnet that is also delegated to another service is rejected.
* **Expect one-time updates in the first preview:** role assignments of the deploying principal no longer name a principal type, so deploying from CI with a service principal works, and values written to Key Vault are marked secret.

This release was tested on the programs it generates, not by deploying to Azure. Run `pulumi preview` on an existing stack first.

<!-- Release notes generated using configuration in .github/release.yml at v3.7.0 -->

#### What's Changed
* Run tests on pull requests and before publishing by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/281
* Merge pull requests after a clean Opus review by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/282
* Add triage-issues skill by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/349
* Keep API Management secrets out of Pulumi.yaml and access keys encrypted in state by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/348
* Add now, next and later to triage-issues by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/353
* Put a version number on issues in triage-issues by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/354
* Bind unbound resources to the only stack and reject stacks that share state by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/357
* Run prebuilt images, pass arguments and resolve AKS endpoints by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/358
* Fix subnet delegation, CI role assignments, Entra scopes, Event Hubs strings and README samples by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/359


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.6.0...v3.7.0


## v3.6.0

_2026-12-22_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.6.0)

<!-- Release notes generated using configuration in .github/release.yml at v3.6.0 -->

#### What's Changed
* Add WithFederatedCredential for user-assigned identities by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/279


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.5.1...v3.6.0


## v3.5.1

_2026-12-13_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.5.1)

#### Before you upgrade

* **Rotate secrets that were in a generated `Pulumi.yaml`.** Earlier versions wrote secret parameters used as environment variables into it as plain text. Rotate any that were in a file you committed or shared.
* **Deploying with secrets needs the stack's secrets provider.** Secret parameters and secret stack outputs are now set as encrypted stack config, so with a local backend set `PULUMI_CONFIG_PASSPHRASE`.
* **Running `pulumi up` on a published project by hand needs the secret keys set first.** `aspire publish` sets no config; set each `aspireSecret…` key with `pulumi config set --secret`.

<!-- Release notes generated using configuration in .github/release.yml at v3.5.1 -->

#### What's Changed
* Resolve secret stack outputs without leaking them into Pulumi.yaml by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/271
* Keep secret parameters in environment variables out of Pulumi.yaml by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/275


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.5.0...v3.5.1


## v3.5.0

_2026-12-13_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.5.0)

#### Before you upgrade

* **Upgrade the Network package together with the Base and resource packages.** `IPulumiAzureResourceWithId` moved to the Base package, so a newer resource package next to an older Network package fails to compile.
* **Enforced network security perimeters need inbound rules.** Key Vault, Storage, Cosmos DB, Event Hubs, Service Bus and SQL Server associated with `WithNetworkSecurityPerimeter` in Enforced mode now use `publicNetworkAccess: SecuredByPerimeter`, so only the perimeter's access rules allow public traffic. Your apps and the SQL database role script need a matching inbound rule; without one for the script, the deployment fails.

<!-- Release notes generated using configuration in .github/release.yml at v3.5.0 -->

#### What's Changed
* CI: assign aspire-sync issues to two4suited by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/265
* FrontDoor: expose profile ID output by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/266
* Network: default publicNetworkAccess to SecuredByPerimeter for Enforced NSP associations by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/267
* WebPubSub: deploy hubs after the apps their event handlers point at by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/268
* Treat Pulumi's unknown sentinel as an unavailable stack output by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/269
* Fix PulumiOutputReference written to Pulumi.yaml as its .NET type name by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/270


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.4.0...v3.5.0


## v3.4.0

_2026-12-11_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.4.0)

<!-- Release notes generated using configuration in .github/release.yml at v3.4.0 -->

#### What's Changed
* Network: support service tags on AzureNspAccessRule by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/260


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.3.0...v3.4.0


## v3.3.0

_2026-12-02_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.3.0)

<!-- Release notes generated using configuration in .github/release.yml at v3.3.0 -->

#### What's Changed
* Foundry: add AzureFunctionToolOptions overload for AddAzureFunctionTool by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/257


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.2.0...v3.3.0


## v3.2.0

_2026-11-23_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.2.0)

<!-- Release notes generated using configuration in .github/release.yml at v3.2.0 -->

#### What's Changed
* Hide Kubernetes and Network resources in run mode by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/252
* EntraId: support run mode (local runs) without deploying first by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/253
* EntraId: WithRedirectUris accepts an EndpointReference by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/254


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.1.0...v3.2.0


## v3.1.0

_2026-11-21_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.1.0)

<!-- Release notes generated using configuration in .github/release.yml at v3.1.0 -->

#### What's Changed
* Support Container App scale settings and rules by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/247


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v3.0.0...v3.1.0


## v3.0.0

_2026-11-19_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v3.0.0)

<!-- Release notes generated using configuration in .github/release.yml at v3.0.0 -->

#### What's Changed
* Upgrade to Aspire 17.0.0 by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/244


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v2.3.2...v3.0.0


## v2.3.2

_2026-11-15_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v2.3.2)

<!-- Release notes generated using configuration in .github/release.yml at v2.3.2 -->

#### What's Changed
* Provision pass: target resources removed from the model by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/239


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v2.3.1...v2.3.2


## v2.3.1

_2026-11-15_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v2.3.1)

<!-- Release notes generated using configuration in .github/release.yml at v2.3.1 -->

#### What's Changed
* Clean up warnings in the Publish packages workflow by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/235


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v2.3.0...v2.3.1


## v2.3.0

_2026-11-15_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v2.3.0)

<!-- Release notes generated using configuration in .github/release.yml at v2.3.0 -->

#### What's Changed
* Fix aspire deploy redeploy: provision step wants to destroy APIM backend/policy by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/231
* ApiManagement: override the backend URL of a compute-targeted backend by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/232


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v2.2.0...v2.3.0


## v2.2.0

_2026-11-15_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v2.2.0)

<!-- Release notes generated using configuration in .github/release.yml at v2.2.0 -->

#### What's Changed
* WithConfig: secret flag and WithProviderConfig shorthand by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/227


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v2.1.0...v2.2.0


## v2.1.0

_2026-11-15_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v2.1.0)

<!-- Release notes generated using configuration in .github/release.yml at v2.1.0 -->

#### What's Changed
* Support local Pulumi backends and plain stack config by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/218
* AppContainers: WithoutAcrPullRoleAssignment for emulators by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/219
* APIM: SystemAssignedIdentity option to avoid failing principalId output on emulators by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/222
* AppContainers: IPulumiPrivateEndpointTarget for the Container Apps environment by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/220
* ApiManagement: networking (VNet integration, private endpoint, publicNetworkAccess) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/221
* AppContainers: deploy locally built images without pushing (#213) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/223
* ApiManagement: `AddApi<T>`(name, path, compute) convenience overload by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/224


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v2.0.0...v2.1.0


## v2.0.0

_2026-11-11_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v2.0.0)

<!-- Release notes generated using configuration in .github/release.yml at v2.0.0 -->

#### What's Changed
* Target .NET 11 by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/208


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v1.6.1...v2.0.0


## v1.6.1

_2026-11-10_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v1.6.1)

<!-- Release notes generated using configuration in .github/release.yml at v1.6.1 -->

#### What's Changed
* Leave app-dependent infrastructure (APIM compute backends) out of the provision pass by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/206
* AppContainers: service-discovery env vars for references to apps in the same environment by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/205


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v1.6.0...v1.6.1


## v1.6.0

_2026-11-09_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v1.6.0)

<!-- Release notes generated using configuration in .github/release.yml at v1.6.0 -->

#### What's Changed
* APIM: OpenAPI import (WithOpenApi) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/198
* APIM OpenAPI import: review fixes by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/199
* API Management: AsExisting(name, resourceGroup) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/197
* ApiManagement: AddBackend from a compute resource (container app ingress FQDN) by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/200


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v1.5.2...v1.6.0


## v1.5.2

_2026-11-08_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v1.5.2)

#### What's Changed
* Hide Pulumi-only resources from the dashboard in run mode by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/188


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v1.5.1...v1.5.2


## v1.5.1

_2026-11-08_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v1.5.1)

#### What's Changed
* Cosmos DB: show Data Explorer link in the dashboard by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/184


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v1.5.0...v1.5.1


## v1.5.0

_2026-11-08_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v1.5.0)

#### What's Changed
* Service Bus: emulator parity and dashboard state by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/174
* Storage: emulator parity, container/queue creation, RunAsExisting, Data Lake, dashboard state by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/175
* Service Bus: emulator Config.json uses the fixed namespace name sbemulatorns by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/179

**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v1.4.0...v1.5.0


## v1.4.0

_2026-11-08_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v1.4.0)

#### What's Changed
* Service Bus: RunAsEmulator and RunAsExisting for local runs by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/166
* Cosmos DB: RunAsEmulator creates declared databases and containers by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/165


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v1.3.1...v1.4.0


## v1.3.1

_2026-11-08_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v1.3.1)

#### What's Changed
* Front Door: WithAzureFrontDoorPrivateLink for App Service environments by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/159
* ContainerRegistry: WithPurgeTask also purges untagged manifests by @two4suited in https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/158


**Full Changelog**: https://github.com/two4suited/Sheridan.Aspire.Pulumi/compare/v1.3.0...v1.3.1


## v1.3.0

_2026-11-08_ · [GitHub release](https://github.com/two4suited/Sheridan.Aspire.Pulumi/releases/tag/v1.3.0)

Adds `AsExisting` / `PublishAsExisting` to `AddPulumiServiceBus`, `AddPulumiAzureContainerAppEnvironment` and `AddPulumiAzureContainerRegistry` (#157).

