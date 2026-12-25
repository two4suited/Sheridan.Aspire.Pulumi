# Sheridan.Aspire.Pulumi.Azure.Kubernetes

Azure Kubernetes Service (AKS) provisioned by Pulumi, with compute deployment through the Pulumi Kubernetes provider.

`AddPulumiKubernetes` provisions an AKS cluster and a container registry and acts as a compute environment: resources that target it are built, pushed and deployed as Kubernetes workloads. It ports `Aspire.Hosting.Azure.Kubernetes` and the deployment half of `Aspire.Hosting.Kubernetes`.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.Kubernetes
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

// Sheridan.Aspire.Pulumi.Azure.Network. AKS uses 10.0.0.0/16 for its services, so the network must not overlap it.
var rg = builder.AddPulumiAzureResourceGroup("shared");
var vnet = builder.AddPulumiVirtualNetwork("vnet", rg, "10.1.0.0/16");

var aks = builder.AddPulumiKubernetes("aks", rg)
    .WithSystemNodePool("Standard_D4s_v5", 1, 5)
    .WithSubnet(vnet.AddSubnet("aks-subnet", "10.1.0.0/20"));

aks.AddNodePool("apps", "Standard_D4s_v5", 1, 5);   // workloads run on the first pool added here

var data = aks.AddPersistentVolume("data").WithCapacity("20Gi");

var api = builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithExternalHttpEndpoints()
    .WithPersistentVolume(data, "/data", env: "DATA_PATH");

var alb = aks.AddLoadBalancer("alb", vnet.AddSubnet("alb-subnet", "10.1.16.0/24"));

aks.AddGateway("public")
    .WithLoadBalancer(alb)   // or WithGatewayClass("...") for a gateway controller you install
    .WithHostname("example.com")
    .WithRoute("/", api.GetEndpoint("http"));

builder.Build().Run();
```

## Features

- Cluster: Free tier, autoscaled `system` pool (`WithSystemNodePool`, `minCount` of at least 1) and `workload` user pool, OIDC issuer and workload identity, plus a Basic registry (`{name}-acr`) with AcrPull for the kubelet identity.
- Per workload: `ServiceAccount`, `ConfigMap`, `Secret`, a `Deployment` (or `StatefulSet` with volumes) and a `ClusterIP` `Service`. The provider is configured from the cluster credentials, so no local kubeconfig is needed. Environment variables that are secret parameters or are read from secret stack outputs go to the `Secret`, the rest to the `ConfigMap`; neither is written to `Pulumi.yaml` (see [secret parameters](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/src/Sheridan.Aspire.Pulumi/README.md#secret-parameters)).
- A container with a prebuilt image (`AddContainer("cache", "docker.io/library/redis", "7.4")`) runs that image as is; only projects and Dockerfile resources are built and pushed. `WithEntrypoint` becomes the container's `command` and `WithArgs` its `args`. Kubernetes has no secret form for arguments: a secret parameter used in `WithArgs` stays out of `Pulumi.yaml`, but is readable in the pod spec.
- `WithHttpProbe` becomes the container's startup, readiness or liveness probe, on the endpoint's container port. A project's HTTPS endpoint is probed over plain HTTP on the port of its first endpoint, which is what it serves; another container's HTTPS endpoint is probed with TLS, unless an HTTP endpoint has the same port. `HTTP_PORTS` lists the ports of all HTTP endpoints of a project.
- Service discovery: `WithReference` between workloads in the cluster resolves to the target's Service, `http://<name>-service:<port>`, also in connection strings and other expressions built from endpoints. Pods serve plain HTTP, so `https+http://<name>` works but `https://<name>` doesn't: `services__<name>__https__0` and `<NAME>_HTTPS` are left out. For a container that serves TLS itself, set the address with `WithEnvironment("API_ADDRESS", api.GetEndpoint("https"))`.
- Node pools: `AddNodePool` adds user pools. All workloads are pinned to the first one (or to the default `workload` pool when you add none), so add the general-purpose pool before special ones such as a GPU pool.
- Workload identity: one shared user-assigned identity with a federated credential per workload service account, so data integrations grant roles to AKS workloads unchanged.
- `AddIngress(...).WithTls(...)` lists the hosts of `WithHostname` and of `WithPath(host, ...)` in the TLS section, so the secret's certificate has to cover all of them.
- `AddGateway(...).WithTls(...)` adds an HTTPS listener per hostname (of `WithHostname` and of the routes), so cert-manager can issue a certificate for each. With several `WithTls` secrets every listener lists all of them, and the gateway controller picks one.
- `WithTls(issuer)`: the gateway isn't programmed while a listener's secret is missing, and cert-manager needs the programmed gateway to get the certificate. So before the deploy, `aspire deploy` creates a temporary self-signed certificate in the `{gateway}-tls` secret (in every `WithTls` secret of that gateway that doesn't exist yet), which cert-manager then replaces. A secret that exists is never changed, so an issued certificate is kept. Until the real certificate is issued, browsers warn about the temporary one. This needs `az` and `kubectl` on the machine that deploys, with network access to the cluster; without them the deploy warns, and you create the secret yourself. A plain `pulumi up` doesn't create it either.
- `WithHelmValue(key, value)` reads both as `helm --set key=value` does, like the official integration: `\.` is a literal dot (`nodeSelector.kubernetes\.io/os`), `name[0]` a list item, `{a,b}` a list, and `true`, `false`, `null` and integers are typed. A backslash takes the next character literally. Other syntax throws. A comma outside a list is kept as part of the value (Helm would reject it). Up to 3.8.0 values were passed as written, so check yours after an upgrade: double each backslash (`C:\\dir`, `^\\d+$`), write `\{` for a value that starts with `{`, such as JSON, and escape its commas as `\,`; `null` and negative integers are now typed.
- `AddIngress`, `AddGateway` (Gateway API), `AddLoadBalancer` (Application Gateway for Containers), `AddCertManager` / `AddIssuer`, `AddHelmChart` and `AddPersistentVolume`.
- Networking: `WithSubnet`, `WithNetworkProfile` and `AsPrivateCluster` (optionally with a Pulumi private DNS zone). With a node subnet, the cluster's identity gets *Network Contributor* on it, which AKS needs to add nodes and internal load balancers, so the deploying identity must be allowed to assign roles there. If you granted that role by hand, remove your assignment first: Azure rejects a second one for the same identity, role and scope. Also `WithWorkloadIdentity` and `WithContainerInsights` (below).

## Container Insights

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var logs = builder.AddPulumiLogAnalyticsWorkspace("logs", rg);   // Sheridan.Aspire.Pulumi.Azure.OperationalInsights
var aks = builder.AddPulumiKubernetes("aks", rg)
    .WithContainerInsights(logs);
```

This turns on the monitoring add-on with managed identity authentication (`useAADAuth`), and creates what that needs: a data collection rule `MSCI-{cluster name}` in the workspace's region, and its association `ContainerInsightsExtension` with the cluster. The rule collects the default Container Insights group, with container logs in the `ContainerLogV2` table. The deploying identity needs rights to create both (Contributor on the resource group has them), and the subscription needs the `Microsoft.Insights` resource provider.

**Upgrading a deployed cluster.** Up to 4.0.1 the add-on used the workspace key (legacy authentication), which Microsoft [no longer supports](https://learn.microsoft.com/azure/azure-monitor/containers/container-insights-authentication). The next `aspire deploy` switches the cluster over in place and adds the rule and the association. Log collection may stop for a short while. Check that new data reaches the workspace, and move queries and alerts that read the `ContainerLog` table to [`ContainerLogV2`](https://learn.microsoft.com/azure/azure-monitor/containers/container-insights-logs-schema). If the deploy is refused or no data arrives, turn the add-on off with `az aks disable-addons -a monitoring -g <group> -n <cluster>` and deploy again after `pulumi refresh`. If you moved the cluster to managed identity by hand, it already has an association named `ContainerInsightsExtension`, which the deploy takes over or rejects as existing; remove yours first.

An existing cluster (`AsExisting`) is never modified, so `WithContainerInsights` does nothing there.

## Existing clusters

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var aks = builder.AddPulumiKubernetes("aks", rg)
    .AsExisting("shared-aks", "platform-rg");   // or PublishAsExisting; null group = the environment's own
```

The cluster is looked up with `getManagedCluster` and never modified; cluster-creation options (`WithSystemNodePool`, `WithSubnet`, `WithNetworkProfile`, `AsPrivateCluster(zone)`, ...) are ignored. In the environment's own resource group, the registry, `AcrPull` for the cluster's kubelet identity and per-workload federated credentials are still provisioned, so the deploying identity needs rights for those. Prerequisites: a kubelet identity; OIDC and workload identity enabled (or call `WithWorkloadIdentity(false)`); any Gateway/ALB add-ons already installed with their permissions. Workloads are only pinned to a node pool when you name one with `AddNodePool`. For a cluster whose public name is disabled, also call `AsPrivateCluster()` so the FQDN output uses the private name. Cross-subscription clusters are not supported. `pulumi destroy` never deletes the cluster, but the application's resource group is deleted, so keep the cluster in another group.

## Notes

- Kubernetes keeps no ASP.NET Core data protection keys. An app with sign-in or antiforgery tokens has to [store them itself](https://learn.microsoft.com/aspnet/core/security/data-protection/configuration/overview), or restarts and extra replicas make them unreadable.
- Resource types keep the upstream names (`KubernetesIngressResource`, ...) but are Pulumi-side types: do not reference `Aspire.Hosting.Kubernetes` in the same AppHost.
- Everything deploys to the `default` namespace; bind mounts are ignored; Helm references must be OCI or URL based.
- Not ported: the Aspire dashboard component and `PublishAsKubernetesService` / Helm chart customization hooks (use `ConfigureInfrastructure` or a Helm release).
- Deployed to Azure by the [end-to-end tests](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/e2e/results.md): node subnet and node pools, workload identity, a gateway on Application Gateway for Containers with TLS, cert-manager, `AddIngress`, persistent volumes, `AddHelmChart`, Container Insights, `AsExisting`, and a prebuilt container that projects call and that calls them. Not yet deployed: `AsPrivateCluster`, `WithNetworkProfile`, `WithContainerRegistry`, `WithForceConflicts`, parameters as values, TLS probes and the Let's Encrypt issuers. A running AKS cluster has real ongoing cost.

## Parameters

`AsExisting` and `PublishAsExisting` also take parameters for the name and resource group, so each environment can name its own: see [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

```csharp
resource.AsExisting(builder.AddParameter("existing-name"), builder.AddParameter("existing-group"));
```

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.Kubernetes`](https://www.nuget.org/packages/Aspire.Hosting.Azure.Kubernetes) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
