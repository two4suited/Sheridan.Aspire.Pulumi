# Results

"Not run" means nobody has tried it, not that it works.

| Resource | Date | `src/` at | Local run | Deploy | Redeploy | Destroy | Bugs |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Storage (blobs, queues, tables) | 2026-12-23 | 150177f | Pass | Pass | Pass: only the container app updated, nothing replaced or deleted | Pass (25 minutes, nothing left) | [#493](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/493), [#505](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/505); both fixed, #505 after this run and not yet redeployed |
| Service Bus (queue, topic, filtered subscription) | 2026-12-23 | a2eff4b | Pass | Not run | Not run | Not run | [#496](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/496), fixed |
| Cosmos DB (database, container) | 2026-12-23 | a2eff4b | Pass | Not run | Not run | Not run | |
| PostgreSQL | 2026-12-23 | a2eff4b | Pass | Not run | Not run | Not run | |
| Redis (Cache and Managed Redis) | 2026-12-23 | a2eff4b | Pass | Not run | Not run | Not run | |
| App Configuration | 2026-12-23 | a2eff4b | Pass | Not run | Not run | Not run | |
| Key Vault, Azure SQL, Event Hubs, SignalR, Web PubSub, AI Search, Kusto, Azure OpenAI, Connector namespace, Foundry | 2026-12-23 | 5e684d2 | No emulator: the AppHost starts and each reference fails with the documented message | Not run | Not run | Not run | |
| Azure SQL, Event Hubs, SignalR (serverless), Web PubSub | 2026-12-23 | f2cd0e3 | No emulator | Pass in centralus (see below) | Pass after `pulumi refresh` and a second try (see below) | Pass, nothing left | |
| Azure SQL, Event Hubs, SignalR (serverless), Web PubSub with a container and emulators (`SqlMessaging`) | 2026-12-25 | 5e5ee1f plus this change | Pass | Not run | Not run | Not run | |
| Functions triggers (Blob, Queue, Service Bus queue and topic, Cosmos DB, queue output) | 2026-12-23 | 5fb5c9a | Pass | Pass (eastus2), all triggers | Pass: nothing replaced or deleted | Pass, nothing left | |
| Web app (frontend and API using Storage, Cosmos DB, PostgreSQL, Redis, Service Bus, App Configuration; Key Vault and Application Insights when deployed) | 2026-12-23 | 4361647 | Pass | Pass in eastus2, on the second deploy (see below) | Pass: nothing replaced or deleted | Pass, nothing left | [#513](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/513), fixed |
| Web app on App Service, with Azure SQL | 2026-12-24 | d4a44e6 | Pass | Pass in westus3, PostgreSQL in centralus (see below) | Pass: nothing replaced or deleted | Pass, nothing left | [#527](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/527), [#528](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/528), fixed |
| Web app on AKS with a gateway, with Azure SQL | 2026-12-24 | d4a44e6 | Pass | Pass in centralus | Pass: nothing replaced or deleted; 503 for some seconds (see below) | Pass, nothing left | |
| Functions with PostgreSQL, Azure SQL and an Event Hubs trigger, on Container Apps | 2026-12-24 | d61906e | Pass (Event Hubs trigger and SQL not run locally) | Pass in centralus, all triggers | Pass: nothing replaced or deleted | Pass, nothing left | |
| The same on AKS | 2026-12-24 | d61906e | Publishes | Pass in centralus | Pass: nothing replaced or deleted (see below) | Pass, nothing left | |
| The same on App Service | 2026-12-24 | f343b3c (first at a commit of #534) | Publishes | Pass with `ContainerUser` set to `root` | Pass: nothing replaced or deleted | Pass, nothing left | [#531](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/531), [#533](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/533), fixed |
| Functions with its own host storage account, on Container Apps | 2026-12-24 | 15777e1 (run at a commit of #537) | Pass | Pass in centralus; every `AzureWebJobsStorage` setting names the account, and no implicit one is made | Pass: nothing replaced or deleted | Pass, nothing left | |
| Functions at the default scale, 5000 queue messages | 2026-12-24 | 15777e1 (run at a commit of #537) | Not run | Pass in centralus, as a redeploy of the row above: 1 to 10 replicas within 18 seconds, back to 1 after about 7 minutes (Storage queue only) | Not run | Pass, nothing left | |
| App Service options: a `B1` plan, no dashboard, its own Application Insights, a prebuilt image with a health probe, a secret parameter | 2026-12-24 | d2e2708 | Pass (the API only; the image was not called) | Pass in westus2 | Pass after `pulumi refresh` (see below): nothing replaced or deleted | Pass, nothing left | [#543](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/543), fixed |
| Deploy options: local backend, `-e prod`, `--Pulumi:Stack` with an ESC region override, a fresh clone | 2026-12-24 | d2e2708 | Pass | Pass in eastus2, centralus and westus2 | Pass: only the container app updated, also from the fresh clone | Pass after using environment variables (see below), nothing left | [#541](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/541), documented |
| Deploy from GitHub Actions with OpenID Connect (`AppHosts/Options`, [run](https://github.com/two4suited/Sheridan.Aspire.Pulumi/actions/runs/51690555708)) | 2026-12-24 | 90d5f3f | Not run | Pass in westus2 | Pass: only the container app updated | Pass (33 minutes, nothing left) | |
| Web app redeploys on Container Apps, with a worker (scaled by a KEDA queue rule) and a job | 2026-12-24 | d2e2708 | Pass | Pass in centralus | Pass: a code change and adding or removing apps left the data resources alone and recreated nothing running (see below) | Pass, nothing left | [#554](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/554) |
| Web app redeploys on App Service | 2026-12-24 | d2e2708 with the fix for #553 | Pass | Pass in westus3, PostgreSQL and SQL in centralus (see below) | Pass: the same | Pass, nothing left | |
| Web app redeploys on App Service, removing an app with the fix for #554 | 2026-12-24 | 3b7fe07 | Not run | Pass in westus3, PostgreSQL and SQL in centralus | Pass: adding and removing an API recreated nothing running and left the data resources alone; it was deleted after `backend` and `web` were updated (see below) | Pass, nothing left; vault, store and workspace purged | [#613](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/613), open |
| App Service dashboard telemetry, upgrading a deployed environment in place from `main` (five apps, P1V3) | 2026-12-24 | 826d659 | Not run | Pass: no app stopped answering during the upgrade; no export errors (the dashboard itself was not signed in to) | Pass: nothing replaced. Turning the dashboard off again: 5-20 s outage | Pass, nothing left | [#590](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/590), fixed |
| Web app redeploys on AKS, with TLS on the gateway | 2026-12-24 | d2e2708 | Pass | Pass in centralus | Adding an app failed (#553); pass with the fix | Pass, nothing left | [#553](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/553), fixed; [#554](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/554) |
| Web app on AKS with one Log Analytics workspace for Container Insights and Application Insights, and a cert-manager certificate on the gateway | 2026-12-24 | 3b7fe07 | Not run (deploy only) | Pass in centralus: container logs arrived; HTTPS verified against the cert-manager CA | Pass: nothing replaced or deleted | Pass, nothing left | |
| Functions and an API with Azure SQL and PostgreSQL behind private endpoints, on Container Apps | 2026-12-24 | d2e2708 | Publishes | Pass in centralus; public access off on both servers | Pass: nothing replaced or deleted | Pass on the third try, nothing left (see below) | [#561](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/561) |
| Functions and an API signing in to PostgreSQL with a password | 2026-12-24 | d2e2708 | Publishes | Pass in centralus | Pass: nothing replaced or deleted; one 503 right after it | Pass, nothing left | |
| Several stacks: identity, network, data and app | 2026-12-24 | d2e2708 | Pass | Pass in centralus, deployed in order | Pass: only the container app updated (see below) | Pass in reverse order, nothing left | |
| Data resource options (`DataOptions`): access keys (Cosmos DB, Managed Redis with and without its own vault), PostgreSQL password, default Cosmos DB SKU, Data Lake, storage role assignments, SQL elastic pool and firewall rule, one registry for two environments with a purge task | 2026-12-24 | 97a8b83 plus this change | Not run (deploy only) | Pass in centralus, on the second deploy | Pass: only the two container apps updated | Pass | [#555](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/555), [#556](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/556), fixed |
| Private endpoints (`DataPrivate`): blobs, queues, Cosmos DB, Managed Redis, PostgreSQL, SQL | 2026-12-24 | 97a8b83 | Not run (deploy only) | Pass in centralus; public network access off on all six | Pass: only the container app updated | Pass on the second `aspire destroy`, nothing left | |
| Existing registry, storage account, SQL server and Managed Redis (`DataExisting`) | 2026-12-24 | 97a8b83 plus this change | Pass for storage with `RunAsExisting` | Pass in centralus, on the second deploy; SQL once the database user was added by hand | Pass: only the container app updated | Pass, shared resources kept | [#557](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/557), fixed |
| Emulator options: Azurite data volume and fixed ports, preview and classic Cosmos DB emulators, Cosmos DB data volume and Data Explorer | 2026-12-24 | 97a8b83 | Pass, except the classic emulator's data volume | | | | [#558](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/558), open |
| Existing resources taken with `AsExisting` (Storage, Service Bus, Key Vault, App Configuration), on Container Apps | 2026-12-24 | d2e2708, local run with the fixes of #548 and #549 | Pass with the fixes (see below) | Pass in eastus | Pass: only the container app updated | Pass: the shared resources survive, then nothing left | [#548](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/548), [#549](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/549), fixed |
| Resource groups, user-assigned identities, federated credentials | 2026-12-24 | d2e2708 and the #539 fix | Pass (identities only exist deployed) | Pass in eastus2 | Pass: only the container apps updated | Pass: the existing group and identity stayed, the credential on it was removed | [#539](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/539), fixed |
| Log Analytics and Application Insights (telemetry) | 2026-12-24 | d2e2708 and the #539 fix | Pass with no connection string | Pass in eastus2 (workspaces in centralus and westus3) | Pass | Pass, after 23 minutes for the Container Apps environment (see below) | |
| Virtual network: subnets, NSG rules, NAT gateway, private endpoints and DNS, private link target, network security perimeter (Learning and Enforced) | 2026-12-24 | d2e2708 | Pass | Pass in westus3 (see below) | Pass: only the container app updated, nothing replaced or deleted | Pass on the second `aspire destroy`, nothing left | [#542](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/542), [#561](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/561), documented |
| Messaging options (`Messaging`, `options`): Service Bus and Event Hubs with chosen roles, a consumer group, SignalR in default mode on `Standard_S1`, Web PubSub event handlers on Container Apps and App Service | 2026-12-24 | d2e2708 plus this change | Pass for Service Bus with a shared SQL Server and `WithConfiguration` | Pass in westus3 | Pass: only the two apps updated | Pass | |
| Private endpoints (`private`): Service Bus (Premium), Event Hubs, SignalR (serverless), Web PubSub | 2026-12-24 | d2e2708 plus this change | Not run (deploy only) | Pass in eastus2; public network access off on all four | Pass: only the container app updated | Pass | |
| `AsExisting` Event Hubs, SignalR and Web PubSub (`existing`) | 2026-12-24 | d2e2708 plus this change | Not run (deploy only) | Pass in westus3 | Pass: only the container app updated | Pass: the shared namespace kept, the added hub and roles gone | |
| Event Hubs on `Basic` (`sku`) | 2026-12-24 | 97a8b83 plus this change | Not run (deploy only) | Pass in westus3 | Pass: only the container app updated | Pass | [#570](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/570), fixed |
| Functions scaling from no instance on Container Apps (see below) | 2026-12-24 | d2e2708 plus this change | Not run | Pass in centralus | Pass: only the two apps updated | Pass | |
| Front Door in front of Container Apps and App Service | 2026-12-24 | 97a8b83 with the fixes of #579 | Pass | Pass in westus2, both `*.azurefd.net` URLs | Pass: nothing replaced or deleted | Pass, nothing left | [#574](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/574), [#575](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/575), fixed |
| Front Door with Private Link to both | 2026-12-24 | the same | Not run | Pass in westus2 (see below): approved connections, both URLs answer, the apps' own host names refused | Pass on the second redeploy (see below): nothing replaced or deleted | Pass, nothing left | |
| API Management, Consumption: OpenAPI file, operations with path parameters, product and subscription key, policies, named values | 2026-12-24 | the same | Pass | Pass in eastus2 | Pass: nothing replaced or deleted | Pass after deleting the subscription (see below) | [#576](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/576), [#578](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/578), fixed |
| API Management `AsExisting`, on a second stack | 2026-12-24 | the same | Not run | Pass | Pass: nothing replaced or deleted | Pass; the service kept | |
| API Management, Developer in a virtual network (External) | 2026-12-24 | the same | Not run | Pass in centralus | Pass: nothing replaced or deleted | Pass after a retry and a redeploy (see below), nothing left; purged | [#577](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/577), [#578](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/578), fixed |
| Front Door to a frontend that calls an API through API Management | 2026-12-24 | the same | Pass | Pass in eastus2 | Pass: nothing replaced or deleted | Pass, nothing left; purged | |
| Private network app (`Private`): Storage, Cosmos DB, PostgreSQL, Service Bus, Key Vault, Azure SQL and a container registry behind private endpoints, on Container Apps and on AKS | 2026-12-24 | 7323fb4 | Pass (the network parts are not there) | Pass in centralus on both; public network access off on every resource with an endpoint | Pass: nothing replaced or deleted | Pass on both after running it a second time ([#561](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/561)); nothing left | |
| AI Search (`AppHosts/Search`, private endpoint, `basic`) | 2026-12-24 | 97a8b83 | No emulator | Pass in westus2 | Pass: only the container app updated | Pass on the second run ([#561](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/561), not yet fixed in that commit) | |
| Kusto (`AppHosts/Kusto`, the no-SLA `Basic` SKU, creation script) | 2026-12-24 | 97a8b83 | No emulator | Pass in westus3 | Pass: only the container app updated | Pass | |
| Azure OpenAI (`AppHosts/OpenAI`, private endpoint, chat and embeddings) | 2026-12-24 | 97a8b83 | No emulator | Pass in eastus2 | Pass: only the container app updated | Pass on the second run ([#561](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/561), not yet fixed in that commit) | |
| Connector namespace (`AppHosts/Connectors`, `office365` connection and MCP server) | 2026-12-24 | 97a8b83 with the fix for [#566](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/566) | No emulator | Pass in centralus; no tool called, since nobody consented to the connection | Pass: only the container app updated | Pass | [#566](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/566), fixed; [#584](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/584) |
| Connector namespace, one Pulumi resource per part (`AppHosts/Connectors`), upgraded from 6d3f622 and on an existing gateway | 2026-12-24 | 4f12df8 | No emulator | Pass in centralus; upgrade as documented; no tool called | Pass: no connector changes | Pass: every declared part deleted, existing gateway kept | [#584](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/584), fixed |
| Sandboxes (`AppHosts/Sandboxes`: identities, egress, lifecycle, new image) | 2026-12-24 | 97a8b83 with the fixes of this run | Pass | Pass in westus2 | Pass: nothing replaced or deleted in Pulumi; the sandboxes are recreated with a new image and get new URLs | Pass, nothing left | [#562](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/562), [#563](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/563), [#564](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/564), [#565](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/565), fixed |
| Foundry (`AppHosts/Foundry`: deployment, project, connections, prompt agent, toolbox with an MCP app; `AsExisting`; private endpoint) | 2026-12-24 | 97a8b83 with the fixes of this run | Foundry Local not run | Pass in westus3 | Pass: only the container apps updated (private: chat checked again) | Pass; accounts and vaults purged | [#562](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/562), [#567](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/567), [#581](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/581), [#582](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/582), [#583](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/583), fixed |
| Foundry web search and Bing grounding tools (a test AppHost outside the repo), and `RunAsFoundryLocal` | 2026-12-25 | 0bb3ece; Bing with the fix in this change | Pass: a chat request answered by a Foundry Local service (run from its SDK; the CLI 0.14.0 service did not start) | Pass in westus3: both agents answered with citations | Pass: 10 unchanged | Pass; resource group deleted and account purged | [#639](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/639), [#640](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/640), fixed |

Notes on the AI and sandbox runs:

- The Connector namespace connection stays `Unauthenticated` until someone consents to it in the portal, and the MCP server answered 404 until then as far as these runs could tell. Calling a tool is untested.
- `RunAsFoundryLocal` needs the full model id the service lists, as the model name or `LocalModelId`. That referencing Foundry without it fails clearly is covered by `AppHosts/NoLocal`.
- The private Foundry app only checks chat: the agent and toolbox steps call the project from the machine that deploys, which a private endpoint shuts out.
- In the sandbox group the system-assigned identity is used by no app: a sandbox only gets the identity named with `WithSandboxIdentity`, plus the group's image-pull identity for pulling.

Notes on the platform run (`AppHosts/Platform`):

- Traces, logs and metrics of each app arrived in the workspace of its own component: the shared workspace for `api`, its own for `worker`. Container console and system logs arrived in the shared workspace, which the environment and a component both used.
- An existing group and an existing identity were used, and a federated credential was added to the identity.
- The `api` signed in as a new and an existing identity through federated credentials whose issuer the app played itself. Azure refuses a managed identity's own token there (`AADSTS700222`). A GitHub Actions sign-in was not repeated; [decision 0003](../docs/src/content/docs/reference/decisions/0003-user-assigned-identity-federated-credentials.md) records one.
- The apps were deployed under other names than in the code, so that test runs on one machine could not push each other's images.
- Destroy left one thing in the existing group: the `Failure Anomalies` smart detector rule that Azure itself adds for a component. Deleting the group removed it.
- The Log Analytics workspaces stayed soft-deleted after destroy. They were purged by hand.
| Container Apps environment (public and internal projects, prebuilt image, probes, replicas, scale rules, manual and scheduled jobs, secret parameter, dashboard on and off, delegated subnet, `AsExisting` environment and registry) | 2026-12-24 | 97a8b83 | Pass | Pass in westus2 (see below) | Pass: only container apps updated, nothing replaced or deleted | Pass, nothing left | |
| Key Vault (`AddSecret`, `GetSecret`, default role, `WithRoleAssignments`, `WithDeployerRoleAssignments`, `AsExisting`, private endpoint) | 2026-12-24 | 97a8b83 | Pass: the reference fails with the documented message (earlier run) | Pass in eastus2, public and private | Pass: only the container app updated | Pass with the fix for #573; the private vaults on a second run (#561) | [#573](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/573), fixed |
| App Configuration (`WithRoleAssignments`, `AsExisting`, private endpoint; data volume, fixed port and anonymous access locally) | 2026-12-24 | 97a8b83 | Pass | Pass, public in westus2 and private in eastus2 | Pass: only the container app updated | Pass, nothing left; the private variant on a second run | |
| Entra ID app registrations (scope, app role, redirect URIs, federated managed identity, existing application) | 2026-12-24 | 97a8b83 | Pass up to the Microsoft sign-in page; nobody signed in | Pass in westus2 (see below) | Pass: only container apps updated | Pass, registrations removed | |
| Entra ID: user sign-in, a call on the user's behalf, admin consent and an app role assignment | 2026-12-25 | 0bb3ece plus this change | Pass: a user signed in | Pass in westus2: a user signed in and the API got `Echo.Read`; both grants and the role assignment were made (see below) | Pass: only the two container apps updated | Pass on the third `aspire destroy`, registrations removed | [#636](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/636), open |
| AKS options (test apps `XkAks`, `XkExist`, not committed): `AddIngress`, persistent volumes, `AddHelmChart`, `AddCertManager`/`AddIssuer`, Container Insights (new and upgraded cluster), `AsExisting` cluster | 2026-12-24 | 3b7fe07 | Publishes | Pass in westus3 | Pass: cluster and claims kept; the `AsExisting` stack was not redeployed | Pass, nothing left | [#615](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/615), fixed in #619 (not redeployed) |
| App Service dashboard telemetry, and a failing health check (`B1`) | 2026-12-24 | 3b7fe07 | Not run | Pass in westus2; **the dashboard accepts no telemetry** (#590); a failing health check does not fail the deploy | Not run | Pass, nothing left | [#590](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/590) |
| Container Apps custom scale rule, `WithImageTag`, `PublishAsExisting` environment and registry, `WithoutAcrPullRoleAssignment` | 2026-12-24 | 3b7fe07 | Not run | Pass in westus2; built images can't be pulled without the AcrPull option, as documented | Pass: nothing replaced or deleted | Pass, nothing left | |
| `WithProjectName`, `WithEscEnvironment`, `WithProviderVersion`, `WithProviderConfig` (also secret) | 2026-12-24 | 3b7fe07 | Not run | Pass; location from the ESC environment | Pass with another provider version: 4 unchanged | Pass, nothing left | |
| API Management StandardV2 with outbound VNet integration; `PublishAsExisting` from a second stack | 2026-12-24 | 3b7fe07 plus test app | Not run | Pass in eastus2 | Pass: only the container app updated | Pass on the first run; purged | [#605](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/605), fixed in #616 (not redeployed) |
| API Management Developer with a private endpoint, then `WithPublicNetworkAccess(false)` | 2026-12-24 | same | Not run | Pass in centralus | Pass: only the service and the container app updated | Pass on the first run; purged | |
| API Management Developer in Internal mode | 2026-12-24 | same | Not run | Pass in westus3 | Pass: only the container app updated | Pass on the first run; purged | |
| Network: own public IPs on a NAT gateway, `WithServiceDelegation`, `AllowOutbound`/`DenyOutbound`/`AllowInbound`/`DenyInbound` (with the StandardV2 run) | 2026-12-24 | same | Not run | Pass; inbound denies not observable (see below) | Pass | Pass | |
| Azure SQL private endpoint with `WithAdminDeploymentScriptSubnet` and `WithAdminDeploymentScriptStorage`; Storage and Service Bus `PublishAsExisting` | 2026-12-24 | same | Pass for Storage and Service Bus on emulators | Pass in centralus | Pass: only the container app updated | Pass on the second run (#561) | |
| Cosmos DB classic emulator `WithPartitionCount(3)` | 2026-12-24 | same | Pass | n/a | n/a | n/a | |
| Foundry options (`XfFoundry`): function, file search, image generation, AI Search, Azure Function and custom tools, toolbox web search and AI Search, `WithAppInsights`, `AddModelDeployment`, capability host (with and without `WithAzureOpenAI`), `PublishAsExisting` | 2026-12-24 | 3b7fe07 | Not run | Partial in westus3: see notes | Pass: 52 unchanged, toolbox versions reused | Pass; purged | [#606](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/606), [#609](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/609), [#610](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/610), [#611](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/611), fixed |
| Release regression on main (local only): check.sh, LocalRunTests without Functions, publish of every AppHost and variant | 2026-12-24 | 3b7fe07 | Pass (899 + 145 unit tests; 26 local passed, 1 skipped; 47 publishes) | | | | |
| Local options: Storage and App Configuration WithDataBindMount, ServiceBus WithConfigurationFile, Storage WithApiVersionCheck | 2026-12-24 | 3b7fe07 | Pass. A relative WithConfigurationFile path resolves against the current directory (works with aspire start, same as the official integration) | | | | |
| A prebuilt container on AKS between two projects, service discovery both ways (`AksContainer`) | 2026-12-25 | af9d5d5 | Pass | Pass in centralus (`Standard_D2s_v4`), through `port-forward` | Pass: only the two project deployments updated | Pass, nothing left | |
| Entra app registration (`azuread` provider: `AddPulumiAzureAdAppRegistration` in a stack of its own) | 2026-12-25 | e181181 | Pass: client id from configuration, nothing provisioned | Pass in eastus2: client id in the API on the first deploy, token for the registration with the managed identity | Pass: only the container app updated | Pass, registration and service principal removed | |
| Existing resources of another stack (`Reuse`: Log Analytics, Application Insights, PostgreSQL, Cosmos DB, AI Search, identity, virtual network, NSG, public IP, NAT gateway, security perimeter, Azure OpenAI, Front Door, Kusto, Sandbox group) | 2026-12-25 | 3888638 plus the test app, with a perimeter profile name since removed | Not run (deploy only) | Pass, the perimeter only with a profile name of its own (#627) | Pass for the second stacks: only the image tag changed; a suspended sandbox was left behind (#629) | Pass; the network needed a rerun (#561), suspended sandboxes had to be deleted by hand (#629); shared resources kept | [#627](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/627), [#629](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/629), both fixed and verified (rows below) |
| Network security perimeter taken with `AsExisting` (two stacks) | 2026-12-25 | b24134a | Not run | Pass in eastus2 | Pass: nothing changed or replaced | Pass: the shared perimeter and `defaultProfile` kept | [#627](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/627), fixed and verified |
| Web app with an event-triggered job (KEDA queue rule) on Container Apps, changed from a manual job | 2026-12-25 | 66d5889 | Not run | Pass in centralus: changed in place; a queue message started an execution that succeeded; the worker scaled from 0 | Pass: nothing replaced or deleted | Pass, nothing left | |
| Sandboxes (`AppHosts/Sandboxes`), redeploy and destroy with auto-suspended sandboxes | 2026-12-25 | b24134a | Not run | Pass in westus2 | Pass: old sandboxes and disk images deleted, no pruning warning | Pass with all sandboxes stopped, nothing left | [#629](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/629), fixed and verified |

Notes on the web app run:

- The subscription used could not create PostgreSQL in `eastus`, so it ran in `eastus2`.
- That first `eastus2` deploy followed right after destroying the `eastus` attempt, under the same names. Six role assignments were deleted seconds after being created, and the container apps could not pull their images. `pulumi refresh` and a second deploy fixed it. Azure's late cleanup of the destroyed resources is the likely cause, but that is not proven.
- The run came before [#517](https://github.com/two4suited/Sheridan.Aspire.Pulumi/pull/517), so each resource had its own group. The shared group has not been deployed for this app.
- No bug is filed for the lost role assignments, since Azure is the likely cause.
- Application Insights was only checked for its connection string, not for telemetry.

Notes on the SQL and messaging run:

- The subscription used could not create SQL servers in `eastus2` ("Provisioning is restricted in this region"), so it ran in `centralus`.
- SignalR failed its first check and passed minutes later, as expected while a new role assignment takes effect.
- About seven minutes after the `centralus` deploy, all five new role assignments were gone, probably Azure's late cleanup of the destroyed `eastus2` attempt under the same names. The unchanged redeploy then failed ("Failed to provision revision ... Operation expired") and the telemetry, signalr and webpubsub checks got 403. It passed after `pulumi refresh` and another deploy. Without the refresh, Pulumi had reported the resources, including the missing assignments, as unchanged.

Notes on the App Service and AKS runs:

- All 11 checks passed on both: blobs, queues, tables, Cosmos DB, PostgreSQL, Redis, Service Bus, App Configuration, Key Vault, Application Insights (connection string only) and SQL.
- No US region tried could run all of App Service on this subscription. It had no plan quota in several, `westus3` refused PostgreSQL (`SkuNotAvailable`), and `westcentralus` has no Application Insights. The server was moved to `centralus` in the test copy only. That run was not clean: the SQL role script failed once (`DeploymentScriptContainerGroupNotFound`) and passed on the next deploy, and the registry needed a new name before it accepted a sign-in.
- The backend, which has no external endpoint, was reachable from the internet on App Service (#527). The deploy warns about that now.
- There was no quota for `Standard_D2s_v5`, so the AKS test copy used `Standard_D2s_v4`.
- AKS answered 503 "no healthy upstream" for about 12 seconds after the redeploy. The test app had no readiness probe, the likely cause. It has one since, not yet deployed to AKS.
- Reusing names across regions on the same day gave passing errors, among them a new container registry that refused sign-in until it got a new name.

Notes on the Functions database runs:

- Right after the AKS redeploy, four triggers (Service Bus queue and topic, Cosmos DB, Event Hubs) did not fire while the old pod was still terminating. They passed once it was gone.
- On Container Apps the API answered one 503 "no healthy upstream" right after the redeploy.
- Creating the Azure SQL database returned `InternalServerError` once in two of the runs; deploying again worked.
- On App Service a function app has to run as root (#533). Without `ContainerUser`, `aspire deploy` stops before creating anything.

Notes on the App Service options run:

- The subscription used had no quota for `B1` in most US regions tried, `eastus2` among them. It ran in `westus2`.
- Four of the five role assignments (all but the `Reader` one on the resource group) were deleted about eight minutes after the deploy, and the blob check got 403. This followed the destroy of the failed `eastus2` attempt under the same names, as in the SQL and messaging run. `pulumi refresh` and another deploy fixed it.
- The secret parameter was not in `Pulumi.yaml` and reached the app setting unchanged.
- Application Insights was only checked for the apps' connection string setting, not for telemetry.
- The health check paths were set on both sites. A failing health check was not tried.

Notes on the deploy options run:

- `aspire destroy` rejects `-- --Pulumi:Stack=... --Pulumi:Esc=...`. It passed with `Pulumi__Stack` and `Pulumi__Esc`. `aspire do pulumi-destroy-<name>` takes the arguments, checked on two resource-group-only stacks.
- Each of the three destroys took 31 to 34 minutes.
- Deploying from CI with OpenID Connect was tested afterwards (the row for GitHub Actions).

Notes on the redeploy runs:

- Each compute target was deployed, redeployed with a code change, redeployed with an added API that `backend` reads, and redeployed without it. Pulumi reported only apps, and what belongs to them, as updated, created, replaced or deleted (and the two queues of the worker and job), and no data resource changed its modification time in the Pulumi state (checked there except for the App Service code change, where Pulumi's summary was used).
- Container Apps also added and removed a worker and a job with their queues. The worker scaled from 0 to 1 replica on a message, and the job's manual execution succeeded. Jobs triggered by a KEDA rule are not supported by the library, so the job is manual. The library has had them since: on 2026-12-25 (66d5889, `centralus`) the same job changed from manual to event-triggered in place, ran by itself on a queue message and not while the queue was empty, a redeploy with no change replaced nothing, and destroy left nothing ([details](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/482#issuecomment-8063427541)).
- `web` answered `/` throughout, except one 503 on AKS during the code change and one while adding the app.
- AKS served `/verify` over HTTPS with a self-signed certificate in the `public-tls` secret. A certificate from cert-manager was not tried.
- On AKS, the `backend-config` ConfigMap is replaced when an app it reads is added or removed. The pods are rolled, the Deployments stay.
- The SQL database could not be created in `westus3` (`InternalServerError`, four times), so the test copy put SQL in `centralus`.
- With the fix for #554, removing the API on Container Apps and AKS deleted it after `backend` and `web` were updated. The queues of the removed worker and job are still deleted first, so `/verify` of the test app fails for that minute on Container Apps. AKS returned one 503 shortly after the removal.

Notes on the AKS shared workspace and cert-manager run:

- The run used `E2E__SharedLogs`, `E2E__CertManager`, `E2E__Tls` and `E2E__Suffix=-k` (see the README). All 11 checks of the backend passed.
- Container Insights with managed identity authentication (#544) worked on the first deploy of a new cluster. `ContainerLogV2` had rows from the `backend-k` and `web-k` pods (namespace `default`) and from the cert-manager pods. `KubePodInventory` also listed `kube-system`. Upgrading a cluster from the legacy authentication was not tried.
- The same workspace held the `AppRequests` and `AppTraces` that `backend-k` sent to Application Insights. Their `AppRoleName` was `unknown_service:dotnet`, since no `OTEL_SERVICE_NAME` is set on AKS.
- cert-manager v1.20.2 came from `AddCertManager`. `AddIssuer` only makes ACME issuers, so the self-signed issuer, the CA and the `Certificate` that wrote `public-tls` were applied with `kubectl`. The gateway was programmed about 8 minutes after it was created. `curl` passed with the CA and failed without it. `WithTls(issuer)` with Let's Encrypt was not tried.
- The redeploy left 65 Azure resources unchanged and updated only the two Deployments (new image tags). The `public-tls` secret stayed the same, and 26 requests to `/` during it all returned 200.
- Destroy took 24 minutes. The vault, the App Configuration store and the workspace were purged afterwards. Helm reported that it kept the cert-manager CRDs, which went with the cluster.

Notes on the App Service rerun of app removal:

- Azure's activity log, 2026-12-25 UTC: the `web` site was updated by 05:44:40, `backend` by 05:44:42, and the removed API's site was deleted from 05:44:43 to 05:44:51.
- The `backend` container from before the redeploy kept answering while the site restarted, so its `/verify` returned 500 at 05:44:53 and 05:45:00, calling the removed API, and passed from 05:45:07 (#613). `web` answered `/` with 200 every time it was polled.
- All 11 checks passed after each of the three deploys, and `extras` too while it was there. No resource ID and no data resource's state changed.
- The apps were deployed as `webs`, `backends` and `extras`, so that their images did not collide with another run on the same machine. As before, the test copy put SQL in `centralus`.

Notes on the private endpoint, password and stacks runs:

- The first destroy with private endpoints was refused because the stack was named with `-- --Pulumi:Stack`, which `aspire destroy` does not take. The second failed on the SQL private DNS zone, which still had its network link (#561); the third passed.
- The stacks run renamed `api` to `stacks-api`, so that its image did not collide with other runs on the same machine. No app can run as an identity of another stack, so the identity stack only tests ordering.
- After the stacks redeploy, `/verify` was answered by the revision from before, 12 seconds after the deploy, and was not called again.
Notes on the data options runs:

- `WithPurgeTask`, run once by hand: of five tags in `purge/a` the two newest stayed, untagged manifests went, and `keep/b`, which the filter does not match, and the apps' images were not touched.
- `WithAccessKeyAuthentication` gives the app the URI of a Key Vault secret, which the test API reads before it makes its client.
- Azure Cache for Redis was not deployed: the subscription has none, so it can't create one (#499).
- Destroy: `DataPrivate` failed once after 35 minutes, with a 409 (nested resources exist) on three private DNS zones whose links had just been deleted (#561), and passed on a second run. `DataExisting` (about half an hour) left the shared resources of `DataOptions`, whose own destroy took over 40 minutes. Nothing was left, and its four vaults were purged.

Notes on the existing resources run:

- All four checks passed when deployed, with the app's managed identity: blobs, messaging, vault and App Configuration. Locally, blobs and messaging passed with the Azure CLI sign-in.
- After destroying `Existing`, the four shared resources and a blob container added by hand were still there. Its queue, topic and role assignments were gone. Destroying its Container Apps environment took 24 minutes.
- `Existing` declares the blob service of the shared account. Versioning, the change feed, both soft delete settings and a CORS rule set on the account beforehand were unchanged after deploy, redeploy and destroy.
- The first deploy pushed another AppHost's local `api` image, built at the same time on the same machine. The project resource was renamed in the test copy.
- This run used only these four resources with `AsExisting`. `DataExisting` above covers a registry, storage, SQL server and Managed Redis.

Notes on the virtual network run:

- `/egress` returned the NAT gateway's address, port 80 did not go out, both storage endpoints resolved to addresses of the endpoint subnet, and the vault refused a caller from outside the subscription's resources as "forbidden by NSP policy". The port 80 check was made stricter after this run.
- The `endpoint-rules` security group only shows that it deploys: its rules are not applied to private endpoints.
- `aspire destroy` took 28 minutes, mostly the Container Apps environment, then failed on one private DNS zone (#561). Run again, it finished in a minute.
- `aspire destroy` rejects `-- --Pulumi:Stack=...` (#541), so the stack was set with `Pulumi__Stack`.

Notes on the messaging options runs:

- The only roles on the Service Bus and Event Hubs namespaces were the ones asked for, not Data Owner. The subscription had only the declared rule, `keep`, and no default rule beside it.
- SignalR in default mode: a client inside the container of the hub failed about one call in five (disconnected before the handshake, or no answer), while a client outside passed 30 of 30. The check tries three times. The cause is not known.
- Both Web PubSub event handlers answered, on the first deploy and after the redeploy.

Notes on the Functions scaling run, with `minReplicas` 0 and the default maximum of 10, each source filled by another app:

| Source | Sent | Instances |
| --- | --- | --- |
| Service Bus queue | 5000 | 0 to 10 in about 20 seconds |
| Service Bus topic subscription | 5000 | 0 to 10 in about 30 seconds |
| Event Hubs | 20000 | 0 to 4, the hub's partitions, in about 20 seconds |
| Cosmos DB | 3000 | 0 to 1: one physical partition, so one instance is the most |
| Blobs | 1000 | 0 to 0 for 4 minutes |

The polling blob trigger does not wake or scale a function app: [Azure only scales it with an Event Grid source](https://learn.microsoft.com/azure/container-apps/functions-overview#event-driven-scaling). The package keeps one instance unless told otherwise, so this only matters with a `minReplicas` of 0.

Notes on the Front Door and API Management runs:

- Front Door answered 404 for up to about 20 minutes after an endpoint was made. With Private Link, the site answered soon after approval, and the Container Apps origin only about 17 minutes later.
- `OriginHealthPercentage` was 0 before the fix (#575) and 100 after it. That was seen on the public profile; the private one and the `Edge` run were not looked at afterwards.
- The first deploy with Private Link ran out of `P0V3` quota in `eastus2`. It was moved to `westus2` without a destroy that had worked, and the registry's `AcrPull` assignment was later gone: the redeploy failed with "Failed to provision revision" and "ACR token exchange ... 401". The same loss after a change of region is noted above for the SQL run.
- The Consumption destroy ran without the #578 fix and was refused because of the subscription. On the Developer service, two destroys failed (412 on API policies, then a named value that the policy still used); with the fix in state the third went through with a subscription on the product.
- After restoring the `AcrPull` assignment by hand, the Private Link redeploy passed; updating the app in that environment took 17 minutes.
- `aspire destroy` of a Container Apps environment took over 30 minutes here.
- VNet modes other than External, StandardV2 and private endpoints on API Management were not run.

Notes on the Container Apps, Key Vault, App Configuration and Entra ID runs:

- Each passed on its first deploy.
- `aspire destroy` failed with a 403 on the secrets `AddSecret` wrote, because the deploying principal had no role on the vault (#573). With the fix, a redeploy and destroy passed. In an existing vault the deploying principal still needs a role, which the test app now asks for with `WithDeployerRoleAssignments`.
- The private Key Vault destroy left the private DNS zone on the first run with the fix (#561, not yet in the code tested); running it again passed. The private App Configuration destroy also needed a second run, with only its zone left.
- `aspire destroy` rejecting `-- --Pulumi:Stack=` is [#541](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/541); `Pulumi__Stack` was used instead.
- The HTTP scale rule took `aca-web` from 1 to 4 replicas, its maximum, under 80 concurrent callers. The CPU and memory rules were only checked in the deployed definition.
- Both jobs succeeded, `aca-manual` when started by hand.
- The roles were read in Azure: the vault and store with a narrower role had only that one, and a write to them was refused.
- The Entra ID web app called the API with an app-only token from its federated managed identity. The API accepts a token without a role (`AllowWebApiToBeAuthorizedByACL`), so that nothing had to be consented or assigned.
- For the existing application only the injected settings and the requested permission were checked: no token was got for it.
- Not run then: `WithAdminConsent`, `PublishWithAppRoleAssignment`, a user signing in, and so a call on behalf of one with the scope. All four passed on 2026-12-25, with the owner signing in and agreeing to the grants. The deploying user was a Global Administrator signed in with the Azure CLI.
- The first destroy failed on the web app's federated identity credential with `Directory_ConcurrencyViolation`, after both grants were deleted. The second failed with a 404 on the API's identifier URI after deleting 12 resources, and the third removed the rest (#636).
- The token of the managed identity carried `Echo.ReadAll` soon after the assignment. After a later redeploy it came without the role again, although the assignment was still in the directory: Azure caches managed identity tokens for hours, and this identity had got one before the assignment.

Notes on the private network app run:

- On Container Apps the first deploy had no endpoints except Service Bus's. The second added the other seven to the deployed resources, after deleting the SQL server's firewall rule and running `pulumi refresh`, as the SQL README says. It took 16 minutes, about 8 of them each for the Cosmos DB account update and then its endpoint.
- From inside, every resource resolved to an address of the network. From outside, on AKS, the storage account and the registry refused the request for network reasons. For Key Vault and Cosmos DB the caller had no data role, so those refusals say nothing about the network: only `publicNetworkAccess: Disabled` was checked for them, and for SQL, PostgreSQL and Service Bus.
- The first destroy of each failed on private DNS zones with "nested resources" (one zone on AKS, three on Container Apps), 38 minutes in on Container Apps. A second run removed them.
- The local run was repeated at 8543ea5 and passed.
- AKS had no gateway and was reached with `kubectl port-forward`. Its nodes were `Standard_D2s_v4`.

Notes on the AKS options run:

- ingress-nginx 4.15.1 from a chart URL gave the ingresses a public address. It applies `WithDefaultBackend` only for an Ingress that has no paths.
- cert-manager issued the gateway's certificate over HTTP-01 from a Pebble server in the cluster (`skipTLSVerify` set with `ConfigureInfrastructure`). The hostname was the gateway's own address, added in a second deploy. Let's Encrypt was not used.
- Data on a disk claim and a shared Azure Files claim survived pod deletion and redeploys; `WithCapacity` 2Gi to 3Gi grew the claim in place.
- A chart removed from the AppHost stays in the cluster, unless it had `WithDestroy`.
- The managed cluster destroy took 16 minutes, about 10 of them for Application Gateway for Containers.
- The upgraded-cluster case was made by deploying 3282efd (before #601) over the new cluster, then main again.

Notes on the App Service and Container Apps options run:

- #590: apps get gRPC `Unauthenticated: Missing authorization header`; anonymous visitors can't open the dashboard.
- Health check: HealthCheckStatus 0 after ~10 minutes, the single instance kept serving.
- `WithImageTag` with scale to zero: a redeploy made no revision, but the next cold start ran the new image.

Notes on the API Management, network and SQL options run:

- StandardV2 gateway requests to api.ipify/icanhazip came from the two public IPs of the NAT gateway; the apps' egress did too.
- DenyInbound rules (80, 31080) deployed with the expected priorities. A temporary deny of 443/31443 added by hand did not block public traffic to an external Container Apps environment either, so inbound effect is not shown by this run.
- Internal mode: no public DNS record; 200 from an app in the VNet at the private IP with the service's host name. The package makes no private DNS for azure-api.net.
- Private endpoint: with public access disabled, 403 from outside and 200 from the VNet through the private DNS zone.

Notes on the Foundry options run:

- [#606](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/606): without a compute resource the first deploy fails every agent and toolbox step; run it again. Fixed afterwards (#617).
- [#609](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/609): the capability host needed Cosmos DB Operator on the project identity; granted by hand for the run. Fixed by #619, and checked on a new account at 8820430: first deploy passed with no grant by hand. [#610](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/610), [#611](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/611) and [#606](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/606) passed in the same run.
- Azure Function tool: called end to end, with the test playing the function on the queues. Storage Queue Data Contributor was granted by hand to the project identity.
- Image generation: the caller has to send the `x-ms-oai-image-generation-deployment` header.
- Computer use: the agent is created, but `computer_use_preview` is refused by gpt-5.4-mini, and no `computer-use` model is listed in the US regions.
- Web search: agent and toolbox created; the toolbox listed `web_search` only with the account name pinned to its subdomain (#610), and without that after #619. No search was run (Grounding with Bing terms). The #610 fix covers new accounts; upgrading an existing one was not run.
- Test app: a `XfFoundry` AppHost, not committed.

Notes on the local regression and options run:

- Functions local run not run (Azure Functions Core Tools is not installed). #558 reproduces with the official integration (classic emulator image).
