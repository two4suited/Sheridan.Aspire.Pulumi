# End-to-end tests

Test apps that run each package locally with `aspire run` and deploy it to Azure with `aspire deploy`. They reference the projects under `src/`, so they test what is on this branch, not a published package. Nothing here is packed. The work is tracked in the milestone [Full testing: local run and Azure deploy](https://github.com/two4suited/Sheridan.Aspire.Pulumi/milestone/2), and the results are in [results.md](results.md).

| Folder | What it is |
| --- | --- |
| `AppHosts/<Name>` | One AppHost per resource type or scenario |
| `TestApi` | The API the per-resource AppHosts deploy. `GET /verify` does a real round trip per resource |
| `AppHosts/Platform` | Resource groups, identities, federated credentials, Log Analytics and Application Insights |
| `EntraApp` | The web app and API of `AppHosts/EntraId` |
| `AppHosts/SqlMessaging` | Azure SQL, Event Hubs, SignalR (serverless) and Web PubSub: a SQL Server container and emulators locally |
| `Functions` | The Functions project of `AppHosts/Functions`, with its own `/verify` |
| `LocalRunTests` | Starts each AppHost as `aspire run` does and calls `/verify` |

`scripts/check.sh` builds all of them. It does not run them: that needs Docker, and Azure for a deployment.

## Run locally

Needs the .NET SDK of `global.json` and Docker. The Functions AppHost also needs [Azure Functions Core Tools](https://learn.microsoft.com/azure/azure-functions/functions-run-local) (`func`).

```bash
E2E_LOCAL=1 dotnet test e2e/LocalRunTests
```

To look around in the dashboard instead: `aspire run --apphost e2e/AppHosts/Storage/E2E.Storage.AppHost.csproj`, then open `/verify` on the `api` resource.

## Deploy to Azure

**Deployments cost money. Agree what will be deployed before deploying it, and destroy it the same day.** Needs the Aspire CLI, the Pulumi CLI (`pulumi login`), Docker and `az login` on the subscription to use.

```bash
export E2E__UniqueName=<something of your own>          # storage account names are global
# export E2E__Location=eastus2                         # if eastus refuses a resource; set it before the first deploy
                                                       # (a subscription may refuse SQL in eastus2 too)
APPHOST=e2e/AppHosts/Storage/E2E.Storage.AppHost.csproj

aspire publish --apphost $APPHOST --output-path /tmp/e2e-storage   # read the generated Pulumi.yaml first
aspire deploy  --apphost $APPHOST

# Verify. Everything is in one resource group, <stack resource>-shared-<stack>.
FQDN=$(az containerapp show -g e2e-storage-shared-dev -n api --query properties.configuration.ingress.fqdn -o tsv)
curl --fail-with-body "https://$FQDN/verify"            # note "revision"

aspire deploy  --apphost $APPHOST                       # again, with no change: nothing replaced or deleted
curl --fail-with-body "https://$FQDN/verify"            # "revision" must have changed
aspire destroy --apphost $APPHOST
az group list --query "[?contains(name, 'e2e-')].name" -o tsv                       # must print nothing
```

To change region or resource group after a deploy, even a failed one, run `aspire destroy` first, purge the soft-deleted names (below), then set `E2E__Location` and deploy. Keep it set for every later deploy of that stack. If a deploy that follows a destroy under the same names then loses role assignments (an app "unable to pull image using Managed identity"), run `pulumi refresh --stack dev` in the folder with the generated `Pulumi.yaml` (`<output>/<stack resource>/pulumi`, as `aspire publish --output-path <output>` writes it) and deploy again. The assignments can disappear several minutes after a deploy that succeeded, and show up as 403 errors or a revision that fails to provision.

Images are built under the app's name (`web`, `api`) before they are tagged for the registry. Two deployments on one machine of apps with the same names can push each other's image, so run them one after the other. If the app answers `/verify` with the wrong checks or not at all, give the resource another name in your copy and deploy again.

`aspire destroy` asks for confirmation; with `--non-interactive` it needs `--yes`. It can take a while: Azure took 24 minutes to delete the Container Apps environment of `AppHosts/Storage` on 2026-12-23. `ScheduledForDelete` in `az containerapp env show` means it is still going.

Every deploy makes a new revision, and the old one keeps answering until the new one is ready. If the second `/verify` still shows the first revision, wait and call it again; if it never changes, the redeploy failed.

A deleted App Configuration store keeps its name until purged. After destroying `AppHosts/AppConfiguration`:

```bash
az appconfig list-deleted --query "[?contains(name, 'e2e')].name" -o tsv
az appconfig purge --name <name> --yes
```

`AppHosts/Redis` deploys only Azure Managed Redis. Set `E2E__LegacyRedis=true` to add Azure Cache for Redis, if your tenant can still create one.

`az` looks at its current subscription, so make sure the deployment went to that one. `aspire destroy` leaves the Pulumi stack and the ESC environment `e2e-storage/dev`, both empty of resources; remove them with `pulumi stack rm` and `pulumi env rm` if you don't want them.

The commands above are for `AppHosts/Storage`. For another AppHost, use the stack name that its `AppHost.cs` passes to `AddPulumiStack` (not always the folder name, such as `e2e-cosmos` for `CosmosDB`), and the public app is `web` in `AppHosts/WebApp`. `AppHosts/NoLocal` has no checks, so its `/verify` returns 500 when deployed; its resources get AppHosts with checks before they are tested on Azure, as `AppHosts/SqlMessaging` (stack `e2e-sqlmsg`) does for four of them. Its SQL database is serverless and pauses when idle: if the check reports that the database is not currently available, call `/verify` again after a minute.

Right after a redeploy of `AppHosts/Functions`, the old revision can still take messages meant for the new one. If a trigger "did not fire", call `/verify` again once the old revision is gone.

`AppHosts/Search`, `OpenAI` and `Foundry` take `E2E__Private=true` for a private endpoint; keep it set for every command on that stack, and give the private Foundry app a stack of its own (`aspire deploy -- --Pulumi:Stack=private`). `AppHosts/Foundry` also takes `E2E__Existing__Foundry` and `E2E__Existing__ResourceGroup` to use the account of another stack. `AppHosts/Sandboxes` takes `E2E__GroupIdentity=none` for a group without a system-assigned identity; `sbx-private-e` answers 401 to anyone not signed in. `AppHosts/Kusto` costs money every hour, so destroy it as soon as it is checked. `AppHosts/Connectors` needs someone to consent to its connection in the portal before a tool can be called. It takes `E2E__Existing__Gateway` and `E2E__Existing__ResourceGroup` to use a gateway that is already there (with a stack of its own), and `E2E__NoMcp=true` to leave out the MCP server config.

Foundry and Azure OpenAI accounts are soft-deleted, as below; purge them before deploying under the same names.

Key Vault and Azure OpenAI are also soft-deleted and keep their names (`az keyvault list-deleted` and `az keyvault purge`, `az cognitiveservices account list-deleted` and `az cognitiveservices account purge`). `AppHosts/WebApp` has a vault and an App Configuration store to purge.

A new role assignment can take a few minutes to take effect, so retry a 403 before calling it a fault.

`/verify` is public while the app is deployed. It only writes and deletes objects of its own, and it is one more reason to destroy the deployment when you are done.

Don't commit subscription or tenant IDs, keys, connection strings, `Pulumi.*.yaml` or your unique name.

### App Service options

`AppHosts/AppServiceOptions` (stack `e2e-appsvc-options`) has a `B1` plan, no dashboard, its own Application Insights, a prebuilt image and a secret parameter. Set `Parameters__apikey` to any made-up value and keep it set; it must not be in the published `Pulumi.yaml`, and the app setting `E2E__ApiKey` of `optionsapi` must equal it. Pick an `E2E__Location` with App Service quota for `B1`. Call `/verify` on `optionsapi` and `/healthz` on `sample`, and check that the group has no dashboard site.

```bash
az webapp list -g e2e-appsvc-options-shared-dev --query "[].defaultHostName" -o tsv
```

### The web app on App Service or AKS

`AppHosts/WebApp` deploys to Container Apps. `E2E__Compute=appservice` or `E2E__Compute=aks` puts the same two apps on App Service or AKS, on a stack of their own (`e2e-webapp-appservice`, `e2e-webapp-aks`). Set it for every command on that stack. When deployed it also has Azure SQL, so pick an `E2E__Location` where the subscription can create both SQL and PostgreSQL.

```bash
# App Service: web is public on its own host name
az webapp list -g e2e-webapp-appservice-shared-dev --query "[].defaultHostName" -o tsv
curl --fail-with-body "https://<the host of web>/verify"

# AKS: web is behind a gateway on Application Gateway for Containers, over plain HTTP
az aks list -g e2e-webapp-aks-shared-dev --query "[].name" -o tsv
az aks get-credentials -g e2e-webapp-aks-shared-dev -n <name> --file /tmp/e2e-kubeconfig
kubectl --kubeconfig /tmp/e2e-kubeconfig wait --for=condition=Programmed gateway/public --timeout=10m
ADDRESS=$(kubectl --kubeconfig /tmp/e2e-kubeconfig get gateway public -o jsonpath='{.status.addresses[0].value}')
curl --fail-with-body "http://$ADDRESS/verify"
```

To see that a redeploy recreates nothing that is running, deploy again with these, then without them:

- `E2E__Extra=true` adds a second API, `extra`, that `backend` reads. Removing it must delete it only after `backend` is updated.
- `E2E__Work=true` (Container Apps only) adds `worker` and `job`, each reading a Service Bus queue. `/verify` then also waits for the worker's answer. To have the worker scale from zero on its queue, also set `E2E__ServiceBusNamespace` to the namespace's name in Azure, which only exists after a first deploy. Without `E2E__ServiceBusNamespace` the job is started by hand, after a `/verify`: `az containerapp job start -g e2e-webapp-shared-dev -n job`. With it, a KEDA rule starts the job when a message is on its queue. Either way an execution succeeds only if it found a message (`az containerapp job execution list -g e2e-webapp-shared-dev -n job`).
- `E2E__Tls=true` (AKS only) adds an HTTPS listener for `web.e2e.test`, with the certificate you put in the `public-tls` secret. The gateway then only answers for that name. Run the first two lines below before the deploy with this setting (the gateway isn't programmed while the secret is missing), and the last one after it:

```bash
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj /CN=web.e2e.test -addext "subjectAltName=DNS:web.e2e.test" -keyout /tmp/e2e-tls.key -out /tmp/e2e-tls.crt
kubectl --kubeconfig /tmp/e2e-kubeconfig create secret tls public-tls --cert=/tmp/e2e-tls.crt --key=/tmp/e2e-tls.key
curl --fail-with-body --cacert /tmp/e2e-tls.crt --connect-to "web.e2e.test:443:$ADDRESS:443" https://web.e2e.test/verify
```

On AKS there are also these. Keep them set for every command on the stack.

- `E2E__SharedLogs=true` adds one Log Analytics workspace, `logs`, that both Container Insights and Application Insights use.
- `E2E__CertManager=true` installs cert-manager in the cluster. With `E2E__Tls=true`, the certificate can then come from it instead of `openssl`: after the deploy, apply (with `kubectl --kubeconfig /tmp/e2e-kubeconfig`) a `selfSigned` issuer, a CA certificate with a `ca` issuer of its own, and a `Certificate` for `web.e2e.test` with `secretName: public-tls`. The gateway is programmed some minutes later. Verify with the CA in the secret: `kubectl --kubeconfig /tmp/e2e-kubeconfig get secret public-tls -o jsonpath='{.data.ca\.crt}' | base64 -d > ca.crt`.
- `E2E__Suffix=-k` renames `web` and `backend` to `web-k` and `backend-k`, on any compute target, so that their images don't collide with another copy deployed from the same machine.

To see container logs arrive, give them some minutes and query the workspace:

```bash
WORKSPACE=$(az monitor log-analytics workspace list -g e2e-webapp-aks-shared-dev --query "[0].customerId" -o tsv)
az monitor log-analytics query -w $WORKSPACE --analytics-query "ContainerLogV2 | where PodNamespace == 'default' | summarize count() by PodName"
```

A destroyed workspace is soft-deleted. To purge it, create the group again, run `az monitor log-analytics workspace recover -g <group> -n <name>`, then `az monitor log-analytics workspace delete -g <group> -n <name> --force true --yes`, and delete the group.

The answer's `revision` is only set on Container Apps. On the other two, a redeploy is checked by what `aspire deploy` reports and by `/verify` still passing.

AKS also needs:

- `kubectl` on the machine that deploys, which `aspire deploy` itself uses.
- The resource providers `Microsoft.ContainerService`, `Microsoft.Network`, `Microsoft.NetworkFunction` and `Microsoft.ServiceNetworking`, and the preview features `ManagedGatewayAPIPreview` and `ApplicationLoadBalancerPreview` of `Microsoft.ContainerService`, as [Azure lists for the add-on](https://learn.microsoft.com/azure/application-gateway/for-containers/quickstart-deploy-application-gateway-for-containers-alb-controller-addon). Registering them changes the subscription.
- A region that has Application Gateway for Containers, and quota for two `Standard_D2s_v5` node pools.

Check the quota before deploying: a subscription may have none for `Standard_D2s_v5` in any region, so set `E2E__VmSize` to one it has (such as `Standard_D2s_v4`). App Service needs plan quota for `P0V3` in the region, which is separate. A subscription may refuse PostgreSQL or SQL in a region too; `E2E__PostgresLocation` puts only PostgreSQL elsewhere.

It makes an `MC_...` resource group too, and the address can take some minutes to answer after the first deploy. Delete `/tmp/e2e-kubeconfig` afterwards.

### Identities and telemetry

`AppHosts/Platform` (stack `e2e-platform`) needs a resource group and an identity made beforehand, which it uses and leaves. Set these for every command:

```bash
export E2E__ExistingGroup=<group> E2E__ExistingIdentity=<identity> E2E__TenantId=$(az account show --query tenantId -o tsv)
az group create -n $E2E__ExistingGroup -l eastus2 && az identity create -g $E2E__ExistingGroup -n $E2E__ExistingIdentity
```

Its group is `e2e-platform-named-<unique name>`, with the apps `api` and `worker`. Call `/verify` on both, then `POST /telemetry/<marker>` on both, and after a few minutes look for the marker in `AppTraces`, `AppDependencies` and `AppMetrics`: of the `logs` workspace for `api`, and of the `own-law` workspace in the existing group for `worker`. Delete the existing group afterwards.

### Virtual network

`AppHosts/Network` puts a Container Apps environment on a subnet with a NAT gateway and security rules, reaches one storage account through private endpoints (blobs, and queues through `AddPulumiPrivateLinkTarget`), and puts a vault (Enforced) and a second storage account (Learning) in a network security perimeter. Locally the network is inert and there is no vault. The stack is `e2e-network`, the app is `netapi`, and the perimeter's rule needs the subscription. Keep it set for every command on the stack:

```bash
export E2E__SubscriptionId=$(az account show --query id -o tsv)
```

`/verify` also checks that both storage endpoints resolve to private addresses and that port 80 doesn't go out. `/egress` returns the address the app is seen at, which must be the NAT gateway's. The vault must refuse you, even with a role on it:

```bash
curl "https://$FQDN/egress"
az network public-ip list -g e2e-network-shared-dev --query "[].ipAddress" -o tsv      # the same address
az keyvault secret list --vault-name <name>                                            # ForbiddenByRbac without a role; with one, refused by the perimeter
```

The second account passes `/verify` with or without its association, so look at the perimeter (`az` installs its `nsp` extension for this):

```bash
az network perimeter association list -g e2e-network-shared-dev --perimeter-name <name> --query "[].{name:name, mode:accessMode}" -o table
```

The environment makes an `ME_...` resource group, Azure may add a Network Watcher of its own in `NetworkWatcherRG`, and the vault is to be purged after destroy. Destroy takes about half an hour, and can fail at the end on a private DNS zone that still has "nested resources": run it again.

### A private network app

`AppHosts/Private` puts the API in a virtual network, with Storage, Cosmos DB, PostgreSQL, Service Bus and, when deployed, Key Vault, Azure SQL and a container registry of its own behind private endpoints. It runs on Container Apps (stack `e2e-private`) or, with `E2E__Compute=aks`, on AKS (stack `e2e-private-aks`, with `E2E__VmSize` as for the web app). Service Bus Premium and the Premium registry are billed by the hour.

`/verify` does the round trips, and its `private` check fails unless every resource with an endpoint resolves to an address of the network. On AKS there is no gateway, so reach `privapi-service` with `kubectl port-forward` as for Functions. From outside, check that `publicNetworkAccess` is `Disabled` on each resource. A refusal from a data API only shows the network when you have a data role on the resource; without one it may just be that.

Purge the vault after destroy. Destroy can fail once on a private DNS zone, as for the virtual network: run it again.

To see that endpoints can be added to resources that are already deployed, set `E2E__Endpoints=false` for the first deploy and unset it for the second (Service Bus keeps its endpoint, since Azure can't change its tier). Before the second, delete the SQL server's firewall rules as the [SQL README](../src/Sheridan.Aspire.Pulumi.Azure.Sql/README.md#adding-an-endpoint-to-a-server-that-is-already-deployed) says.

### Functions

`AppHosts/Functions` takes the same `E2E__Compute`, `E2E__VmSize` and `E2E__PostgresLocation` settings. It has two apps: `api` is the function app (its triggers and databases) and `reader` is an ordinary API on the same databases. Call `/verify` on both. Azure SQL and the Event Hubs trigger are only there when deployed.

Keep `E2E__VmSize` and `E2E__PostgresLocation` set for every command on the stack, as with `E2E__Compute`, and likewise `E2E__HostStorage` and `E2E__Scale`: without them a redeploy changes the node pools or replaces the server.

The stacks are `e2e-functions`, `e2e-functions-appservice` and `e2e-functions-aks`, and each resource group is `<stack name>-shared-dev`. The Azure SQL database pauses when idle: if `sql` fails with a timeout or "not currently available", call `/verify` again after a minute.

`E2E__HostStorage=own` gives the Functions host a storage account of the app's choosing. `/verify` passes either way, so look: the group has `hoststorage` and no `funcstorage` account, and the `AzureWebJobsStorage__*` settings of `api` name it. `E2E__Scale=default` leaves the scale at its default, to watch it follow the queue. This covers the Storage queue only, on Container Apps. `/verify` needs one instance and an empty `e2e-queue`, so run it before, without this setting. `/flood` is public too and leaves its messages until they are handled:

```bash
curl -X POST "https://<api>/flood?count=5000"
az containerapp show -g e2e-functions-shared-dev -n api --query properties.template.scale       # no maxReplicas, or Azure's default of 10
az containerapp replica list -g e2e-functions-shared-dev -n api --query "length(@)"             # rises above 1, then falls again
```

To see it follow the other event sources, deploy once without `E2E__Scale`, then again with `E2E__Scale=zero` (no instance when idle). `reader` then has a `/flood` of its own that sends to one source, so that the function app gets no HTTP request and only the source can wake it. It is public and unauthenticated while deployed, and what it writes to Cosmos DB and blobs stays until destroy:

```bash
curl -X POST "https://<reader>/flood?source=servicebus&count=5000"   # or topic, eventhub (20000), cosmos, blob
```

Wait for no replica (`az containerapp replica list`) before each one. A Cosmos DB trigger can't go past one instance on a new database, and Event Hubs not past the hub's four partitions. `E2E__Suffix=-b` names the stack and the two apps apart from another run on the same subscription and machine.

For the databases (#486), each case on a stack of its own because it changes what exists: add `-- --Pulumi:Stack=private` (or `password`) to `aspire publish` and `aspire deploy` (`aspire destroy` takes no arguments after `--`: set `Pulumi__Stack` for it), which makes the group `e2e-functions-shared-private` (or `-password`), and keep the settings for every command.

- `E2E__Private=true` (Container Apps only) puts the apps in a virtual network with private endpoints on both databases. `/verify` passes without it too, so look: `publicNetworkAccess` is `Disabled` on both servers. Azure may refuse to delete `sql-aci-subnet` for a while on destroy ([SQL package README](../src/Sheridan.Aspire.Pulumi.Azure.Sql/README.md#private-endpoint)), or a private DNS zone right after its network link ([#561](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/561)): wait and run it again.
- `E2E__PostgresPassword=true` signs in to PostgreSQL with a password: `export Parameters__postgrespassword=<a long random one>` first. Look that `authConfig.passwordAuth` is `Enabled` on the server. It also makes a Key Vault (the `postgresKeyVaultName` stack output, read it before destroying), which keeps its name after destroy until purged.

On AKS this app has no gateway, so it needs neither the preview features nor `Microsoft.ServiceNetworking`. Reach the services through the API server, and start `port-forward` again after a redeploy, which replaces the pod:

```bash
az aks list -g e2e-functions-aks-shared-dev --query "[].name" -o tsv
az aks get-credentials -g e2e-functions-aks-shared-dev -n <name> --file /tmp/e2e-kubeconfig
kubectl --kubeconfig /tmp/e2e-kubeconfig port-forward service/api-service 8080:8080     # reader-service for the other
curl --fail-with-body http://localhost:8080/verify
```

### Several stacks, existing resources and other options

`AppHosts/Stacks` puts identity, network, data and the app in a stack each (`e2e-stacks-<part>`). One `aspire deploy` deploys them in order and `aspire destroy` removes them in reverse. `api` is in `e2e-stacks-app-compute-dev`, and the other groups are `e2e-stacks-<identity|network|data>-<identity|network|data>-dev`; the environment in a VNet also makes an `ME_...` group. What has to stay in one stack is covered by the unit tests, not here.

`AppHosts/Existing` takes its storage account, Service Bus namespace, vault and App Configuration store with `AsExisting` from those that `AppHosts/Shared` makes. Deploy `Shared` (stack `e2e-shared`), then set the names Azure shows in `e2e-shared-shared-dev`, and keep them set for every later command on `Existing`:

```bash
G=e2e-shared-shared-dev
export E2E__Existing__Storage=$(az storage account list -g $G --query "[0].name" -o tsv)
export E2E__Existing__ServiceBus=$(az servicebus namespace list -g $G --query "[0].name" -o tsv)
export E2E__Existing__KeyVault=$(az keyvault list -g $G --query "[0].name" -o tsv)
export E2E__Existing__AppConfiguration=$(az appconfig list -g $G --query "[0].name" -o tsv)
```

`Existing` (stack `e2e-existing`) deploys its `api` to `e2e-existing-shared-dev`.

To run it locally against the shared resources, first give yourself `Storage Blob Data Contributor` on the account and `Azure Service Bus Data Owner` on the namespace, then `az login` and `aspire run --apphost e2e/AppHosts/Existing/E2E.Existing.AppHost.csproj`. Locally it checks blobs and messaging only.

Destroying `Existing` removes what it added (its queue, topic and role assignments) and must leave what `Shared` made. Destroy `Shared` after it, and purge its vault and App Configuration store.

`AppHosts/Reuse` takes with `AsExisting` what the AppHosts above don't, deploy only. `E2E__Set` picks `data` (Log Analytics, Application Insights, PostgreSQL, Cosmos DB, AI Search, user-assigned identity), `network` (virtual network, NSG, public IP, NAT gateway, security perimeter), `ai` (Azure OpenAI, Front Door), `kusto` (billed by the hour: destroy it as soon as it is checked) or `sandbox` (sandbox group, registry, identity). Set `E2E__Location` too (PostgreSQL worked in `centralus`, the sandbox group in `westus2`). Deploy without `E2E__Existing__Group` to make the shared resources (stack `e2e-reuse-<set>-shared`), then set it to their group and `E2E__Existing__<Name>` to the names Azure shows there, and deploy again (stack `e2e-reuse-<set>-existing`, app `reuse-<set>`). The names are `Logs`, `Insights`, `Postgres`, `Cosmos`, `Search`, `Identity`; `Vnet`, `Rules`, `Address`, `Nat`, `Perimeter`; `OpenAI`, `FrontDoor`; `Kusto`; and `Sandboxes`, `Registry`, `Identity`. `network` also needs `E2E__SubscriptionId`, and its `/egress` must return the shared `sharedip` address. In `ai`, call `/verify` on the `*.azurefd.net` URL too once it answers. Destroy the existing stack first, check that the shared resources are still there, then destroy the shared one. In `data`, `/verify` only checks that there is a connection string: to see telemetry arrive, `POST /telemetry/<marker>` as for `AppHosts/Platform` and look in the shared workspace. Purge the vault of `network`, the OpenAI account and the workspaces.

`AppHosts/Options` changes the defaults: `E2E__LocalBackend=<folder>` for a local backend (set `PULUMI_CONFIG_PASSPHRASE` too), `E2E__Location`, `aspire deploy -e prod` and `aspire deploy -- --Pulumi:Stack=<name>`. Its stack is `production` without `-e` or `--Pulumi:Stack`, and its group `e2e-options-shared-<stack>`. Keep each setting for every command on that stack. `aspire destroy` takes no `-- --Pulumi:...` arguments, so set `Pulumi__Stack` and `Pulumi__Esc` as environment variables for it. The API of this app is named `options-api`. A fresh clone, with the same backend and passphrase, must deploy it again with no change.

### Options of the data resources

Three deploy-only AppHosts cover what the per-resource ones leave at their defaults. `AppHosts/DataOptions` (stack `e2e-dataopt`): access keys, a PostgreSQL password, the default Cosmos DB SKU, Data Lake, chosen storage roles, a SQL elastic pool and firewall rule, and one registry with a purge task for two environments. `AppHosts/DataPrivate` (`e2e-datapriv`): storage, Cosmos DB, Managed Redis, PostgreSQL and SQL behind private endpoints. `AppHosts/DataExisting` (`e2e-dataex`): the registry, storage account, SQL server and Managed Redis of `DataOptions`, with `AsExisting`. Deploy it after `DataOptions` and destroy it first. SQL and PostgreSQL may need `E2E__Location=centralus`.

```bash
export Parameters__pgpassword=<a long random one>
export E2E__ClientIp=<your public address>   # lets you reach the DataOptions SQL server
# For DataExisting, the names Azure shows in e2e-dataopt-shared-dev:
export E2E__Existing__Registry=<name> E2E__Existing__Storage=<name> E2E__Existing__Sql=<name> E2E__Existing__Redis=<name>
```

The public apps are `opt-api-a` and `opt-web-a`, `priv-api-a` and `ex-api-a`. In `DataExisting` the `sqldb-ex` check fails until you make yourself the server's Microsoft Entra admin (`az sql server ad-admin create`) and run the statements of the [SQL package README](../src/Sheridan.Aspire.Pulumi.Azure.Sql/README.md#existing-servers-create-the-database-users-yourself) in `existingdb` for `e2e-dataex-env-mi-dev`.

The purge task only matches repositories under `purge/`. Import some tags with `az acr import`, run it with `az acr task run -r <registry> -n purgeOldImages`, and the two newest of each repository stay. `DataOptions` leaves four soft-deleted vaults to purge.

Locally, `E2E__Persist=true` gives `AppHosts/Storage` and `AppHosts/CosmosDB` a data volume and fixed ports, `E2E__Emulator=preview` or `classic` picks another Cosmos DB emulator, and `E2E__RunAsExisting__Storage=<name>` with `E2E__RunAsExisting__Group=<resource group>` runs `AppHosts/Storage` against an account in Azure.

### From CI

The [E2E deploy from CI](../.github/workflows/e2e-deploy.yml) workflow deploys `AppHosts/Options` as the stack `ci` with OpenID Connect, verifies, redeploys and destroys it. Start it with `gh workflow run e2e-deploy.yml`; the top of the file says what it needs. The state lives only in the job, so if the job dies, delete `e2e-options-shared-ci` by hand. Remove the identity and the environment when you are done testing.

### Messaging options

`AppHosts/Messaging` covers what the per-resource AppHosts leave at their defaults for Service Bus, Event Hubs, SignalR and Web PubSub. `E2E__Variant` picks one, each on a stack and group of its own (`e2e-msg<variant>`, `e2e-msg<variant>-shared-dev`, app `api-<variant>`):

- `options`: roles, a consumer group, SignalR in default mode, and Web PubSub event handlers on Container Apps and on App Service (needs `P0V3` quota). Look that the only roles on the namespaces are those asked for, and that the subscription's only rule is `keep`.
- `private`: all four behind private endpoints, so public access is off. Service Bus becomes Premium: destroy it soon.
- `existing`: the Event Hubs namespace (with a hub of its own added), SignalR and Web PubSub of `options`, taken with `AsExisting`. Deploy `options` first, set `E2E__Existing__EventHubs`, `__SignalR` and `__WebPubSub` to the names in its group, and destroy this one first. (Service Bus with `AsExisting` is in `AppHosts/Existing`.)
- `sku`: Event Hubs on `Basic`.

`E2E__CustomEmulator=true` on `AppHosts/ServiceBus` runs the emulator with a SQL Server of the app's own and a queue added by `WithConfiguration`; the local tests run it too.

### Front Door and API Management

`AppHosts/FrontDoor` puts Front Door in front of an app on Container Apps and one on App Service. Front Door has no `/verify`: call `/echo/<anything>` on both `*.azurefd.net` URLs, which answers with the app and the `X-Azure-FDID` header. A new endpoint answers 404 for up to 20 minutes.

```bash
az afd endpoint list -g e2e-frontdoor-shared-dev --profile-name $(az afd profile list -g e2e-frontdoor-shared-dev --query "[0].name" -o tsv) --query "[].hostName" -o tsv
```

Front Door's `OriginHealthPercentage` metric should read 100. `E2E__Private=true` (a stack of its own, since the profile becomes Premium) turns on Private Link to both. The apps' own host names are refused at once, but Front Door only answers once both connections are approved, which on Container Apps took 17 minutes more:

```bash
for id in $(az containerapp env list -g <group> --query "[].id" -o tsv) $(az webapp list -g <group> --query "[].id" -o tsv); do
  az network private-endpoint-connection list --id $id --query "[?properties.privateLinkServiceConnectionState.status=='Pending'].id" -o tsv |
    xargs -n1 az network private-endpoint-connection approve --id
done
```

App Service needs `P0V3` quota in the region.

`AppHosts/ApiManagement` needs `export Parameters__apimsecret=<anything long>`. The gateway serves `/imported/echo/1` (operations from `openapi.yaml`), `/proxy/echo/1` (every path) and `/modeled/echo/1`, which needs the key of a subscription to `e2e-product`: create one in the portal or with `az rest`. The answer shows the headers the policies added. `E2E__Apim__Sku=Developer E2E__Apim__VNet=true` puts a Developer service in a virtual network, which takes about half an hour. To add an API to that service from a second stack (`AsExisting`), set `E2E__Apim__Existing` to its name, `E2E__Apim__ExistingGroup` to its group and `E2E__Apim__BackendUrl` to an app's URL; it serves `/existing/echo/1`. API Management is soft-deleted:

```bash
az apim deletedservice list --query "[].{n:name,l:location}" -o tsv
az apim deletedservice purge --service-name <name> --location <location>
```

`AppHosts/Edge` has both: `web` behind Front Door calls `api` through API Management, so `/verify` on the `*.azurefd.net` URL goes through all of them.

### Container Apps, Key Vault, App Configuration and Entra ID

`AppHosts/ContainerApps` (stack `e2e-aca`) has the apps `aca-web` (public), `aca-backend` and `aca-nginx`, and the jobs `aca-manual` and `aca-cron`. Set `export Parameters__apitoken=<a random value>`; it must show up as a secret of `aca-web`, not as a plain value. Look at the probes, scale rules and job runs in Azure: `/verify` only checks the secret and the calls. Every variant below needs a stack of its own: keep `export Pulumi__Stack=<name>` set for all commands on it, since `aspire destroy` rejects `-- --Pulumi:Stack=` (#541) and would otherwise take the default stack. `E2E__Dashboard=false` and `E2E__Subnet=true` are such variants. To test `AsExisting`, deploy a second stack with `E2E__Existing__Environment`, `E2E__Existing__Registry` and `E2E__Existing__Group` set to what the first made; its apps end in `x`. Destroy it before the first.

`AppHosts/KeyVault` (stack `e2e-kv`, app `kv-api`) needs `Parameters__fromparameter` and `E2E__ConfigSecret`, the second secret, which comes from stack config. `AppHosts/AppConfiguration` (app `config-api`) adds a store it may only read when deployed. Both take `E2E__Private=true`, on a stack of their own (look that `publicNetworkAccess` is `Disabled`), and `AsExisting` for something made outside the stack, in the group `E2E__Existing__Group`: `E2E__Existing__KeyVault`, a vault with RBAC and a secret `preexisting`, or `E2E__Existing__AppConfiguration`, a store. Delete those yourself, and purge every vault and store.

`AppHosts/AksContainer` (stack `e2e-akscontainer`) puts a prebuilt nginx container, `relay`, between the projects `web` and `api` on AKS. Set `E2E__VmSize` and `E2E__Suffix` as for the web app if you need them, and keep them set for every command. There is no gateway, so reach the services with `kubectl port-forward` (`service/web-service` and `service/relay-service`, with any suffix after the name). `/verify` on `web` covers web to relay to api; `/env` and `/back` on `relay` cover the `GetEndpoint` address and relay to web. After `aspire destroy`, the `MC_...` group must be gone too.

`AppHosts/AzureAd` (stacks `e2e-azuread`, and `e2e-azuread-entra` with the Pulumi stack `entra-dev`) registers an app through the `azuread` provider, signed in as the Azure CLI, and gives its client id to `azuread-api` in `e2e-azuread-shared-dev`. It creates no secret, grants no consent and assigns no role. `/clientid` must be the registration's (`az ad app list --display-name e2e-azuread-azuread-registration-entra-dev --query "[].appId" -o tsv`), and `/verify` gets a token for it with the app's managed identity and checks its signature, issuer and audience. Locally there is only the check that a client id arrived: set `AzureAd:ClientId` in the AppHost's user secrets. After `aspire destroy`, the `az ad app list` above and `az ad sp list` with the same `--display-name` must print nothing.

`AppHosts/EntraId` (stack `e2e-entra`) registers apps in your directory and `aspire destroy` removes them (Entra keeps a deleted registration restorable for 30 days). It grants no consent and assigns no role unless `E2E__AdminConsent=true`, which needs a deploying principal that may do both in the directory; keep it set for every command on the stack. Without it, the user is asked to consent at sign-in, which the directory must allow. `/verify` is on `entra-site`: the web app gets a token with its federated managed identity and calls the API, which must refuse a call without one. `/signin` redirects to Microsoft; signing in is up to you, and a deployed app then calls `/on-behalf`, which must show status 200 and the scope `Echo.Read`. `/verify-identity` shows the roles in a token of the managed identity: `Echo.ReadAll` once it is assigned, though a token cached from before the assignment can lack it for hours. `E2E__ExistingApp__TenantId`, `__ClientId` and `__ScopeId` name a registration you made, with the identifier URI `api://<client id>` and a scope `Existing.Read`. To sign in locally, set `Entra:entra-web:TenantId`, `Entra:entra-web:ClientId` and the same for `entra-api` in the AppHost's user secrets and open `https://localhost:7443/signin`. A value set earlier with `aspire secret set` overrides the user secret, so look at `aspire secret list` if the app signs in with the wrong registration.

## Add a resource

1. Add a check to `TestApi/Checks.cs` under the connection name the AppHost uses, with the Aspire client integration an app would use.
2. Add `AppHosts/<Name>`, copying `AppHosts/Storage`. Name the checks in `E2E__Checks`: a name without a check stops the API at startup, and no names at all fails `/verify`. Put every Azure resource in the shared group with `.WithResourceGroup(group)`, or it gets a group of its own.
3. Add it to `Sheridan.Aspire.Pulumi.slnx`, reference it from `LocalRunTests` and add a test there.
4. Add its row to [results.md](results.md).
5. Extend the runbook's leftover check for what the resource leaves elsewhere. AKS and a Container Apps environment in a VNet make a second resource group (`MC_...`, `ME_...`). Key Vault, Azure OpenAI, API Management and App Configuration are soft-deleted and block the next deploy under the same name until purged.

A resource with no emulator or container can't pass a local run. Reference it, and name its check, only when `builder.ExecutionContext.IsPublishMode`, so that the rest of the app still runs locally. Declare it in `AppHosts/NoLocal` with a consumer, which checks that referencing it under `aspire run` fails with the documented message.

## Record a result

Add or update the row in [results.md](results.md) with the date and the commit tested. File each fault as a bug in the milestone and link it in the row.
