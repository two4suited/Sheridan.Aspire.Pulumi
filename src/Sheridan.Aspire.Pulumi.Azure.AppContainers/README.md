# Sheridan.Aspire.Pulumi.Azure.AppContainers

Azure Container Apps environment provisioned by Pulumi, a drop-in for `AddAzureContainerAppEnvironment`.

`AddPulumiAzureContainerAppEnvironment` is a compute environment: resources opt in with `WithComputeEnvironment`, are built and pushed to the environment's registry, and are deployed as container apps.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.AppContainers
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithExternalHttpEndpoints()
    .WithComputeEnvironment(acaEnv);

builder.Build().Run();
```

## Features

- .NET apps get `autoConfigureDataProtection`, as with the official integration, so sign-in cookies and antiforgery tokens outlive restarts, new revisions and extra replicas.
- Provisions a Log Analytics workspace, container registry, an AcrPull identity and the managed environment, plus a `ContainerApp` per targeted resource.
- Customize with `WithAzureContainerRegistry`, `WithAzureLogAnalyticsWorkspace`, `WithAcrPullIdentity` and `WithDashboard`; add VNet integration with `WithDelegatedSubnet`, which also delegates the subnet to `Microsoft.App/environments`.
- Azure emulators (e.g. floci-az) don't implement every control-plane API. `WithDashboard(false)` skips the Aspire dashboard component (`Microsoft.App/.../dotNetComponents`), and `WithoutAcrPullRoleAssignment()` omits the AcrPull role assignment (`Microsoft.Authorization/roleAssignments`) together with the apps' user-assigned identity, identity-based `registries` auth, `dependsOn` and the `AZURE_CLIENT_ID` variable, so images are pulled without registry auth. The environment's identity is still created (and referenced by outputs) but isn't attached to the apps, so data-plane role assignments made for it by other integrations have no effect on the apps (and those integrations still emit their own `roleAssignments`, which an emulator without `Microsoft.Authorization` will reject if an app references them). Don't use it against real Azure: the apps can't pull from the private registry. It also overrides `WithAcrPullIdentity` (the supplied identity isn't attached to the apps).

  ```csharp
  var rg = builder.AddPulumiAzureResourceGroup("shared");
  builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg)
         .WithDashboard(false)
         .WithoutAcrPullRoleAssignment();
  ```

- Private endpoints: the environment is an `IPulumiPrivateEndpointTarget` (group `managedEnvironments`, zone `privatelink.<location>.azurecontainerapps.io`), so `peSubnet.AddPrivateEndpoint(env)` works and sets `publicNetworkAccess: Disabled` on the environment. Azure requires a workload-profiles environment for this (the one created here is). The zone name embeds the region. The safest is to call `WithLocation("<short region name>")` (e.g. `westeurope`) on the environment **before** `AddPrivateEndpoint`, which gives each region its own zone. Without it the zone is `privatelink.eastus...`, unless the AppHost puts every environment in that zone in one other region, with `WithConfig("location", ...)` on the stack or a later `WithLocation`: then the zone gets that region's name, and its Aspire and Pulumi names (and `GetOrCreatePrivateDnsZone`) keep `eastus`. The zone keeps the `eastus` name when the environments differ, there is another Container Apps zone or something else refers to the zone, and publishing warns about each environment that needs another one. A location from ESC or `pulumi config` is not seen, so call `WithLocation` then. For `AsExisting` environments the private endpoint is still created, but `publicNetworkAccess` is not changed and `WithLocation` must be set to the existing environment's region (publishing warns without it).
- Upgrading a deployment whose environment is in another region than its zone, as above: the next deploy replaces the zone, its virtual network links and the endpoint's DNS zone group. If you made the right zone yourself, outside the AppHost, remove it and its link first, or keep the old zone with `ConfigureInfrastructure(infra => infra.PrivateDnsZone.Set("privateZoneName", "privatelink.eastus.azurecontainerapps.io"))` on it. Other deployments don't change.
- Scale settings per compute resource, the Pulumi counterpart of `PublishAsAzureContainerApp((infra, app) => app.Template.Scale...)`. They are emitted into the `azure-native:app:ContainerApp` `template.scale` (the default is a single fixed replica). Ignored for resources published as jobs:

  ```csharp
  builder.AddCSharpApp("api", "Api/Api.csproj")
         .WithExternalHttpEndpoints()
         .WithPulumiContainerAppScale(minReplicas: 1, maxReplicas: 10, cooldownPeriod: 30)
         .WithPulumiHttpScaleRule("http-concurrency", concurrentRequests: 10)
         .WithPulumiCpuScaleRule("cpu", utilizationPercentage: 70);
  ```

  `WithPulumiMemoryScaleRule` and `WithPulumiCustomScaleRule(name, kedaType, metadata, useEnvironmentIdentity)` (queues and other KEDA scalers; the identity option authenticates with the environment's shared identity) are also available, and `PublishAsPulumiContainerApp(scale => ...)` exposes the full `PulumiContainerAppScale` (including `PollingInterval`). `MaxReplicas` defaults to 1, or 10 once a rule is added. Scale to zero (`minReplicas: 0`) needs an HTTP or event-driven rule; CPU and memory rules cannot scale to zero.
- Other resources in the same stack can point at an app's public URL (e.g. Web PubSub event handlers), provided it has external ingress.
- Container Apps jobs via `PublishAsPulumiContainerAppJob` (started by hand) and `PublishAsScheduledPulumiContainerAppJob` (on a cron schedule).
- Jobs that events start, through KEDA rules, via `PublishAsEventTriggeredPulumiContainerAppJob`:

  ```csharp
  builder.AddCSharpApp("job", "Job/Job.csproj")
         .WithReference(messaging)
         .PublishAsEventTriggeredPulumiContainerAppJob(scale =>
         {
             scale.MaxExecutions = 5;
             scale.AddRule("queue", "azure-servicebus",
                 new Dictionary<string, string> { ["namespace"] = serviceBusNamespace, ["queueName"] = "jobs", ["messageCount"] = "1" },
                 useEnvironmentIdentity: true);
         });
  ```

  `serviceBusNamespace` is the namespace's name in Azure. `useEnvironmentIdentity` needs the identity to hold the role the scaler needs, which `WithReference(messaging)` grants.
- The environment's shared identity is granted data-plane roles by the data integrations (Cosmos DB, Storage, Service Bus, Key Vault, ...) automatically when an app references them.
- Images are tagged with a per-deploy timestamp so every deploy creates a new revision. `WithImageTag("dev")` uses a stable tag instead; note that re-deploying a rebuilt image under an unchanged tag does not create a new revision, so the new code is not rolled out until the tag changes or a restart is forced.
- `WithLocalImages()` tags the locally built image (instead of pushing it) `<loginServer>/<app>:<tag>` without pushing or running `az acr login`, for emulators (such as floci-az) that run replicas through the host Docker daemon, which uses a locally present image as-is:

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg)
       .WithLocalImages()
       .WithImageTag("dev");
```
- An environment variable holding a secret parameter, or read from a secret stack output (for example a PostgreSQL password connection string), becomes a container app secret (`configuration.secrets`) referenced with `secretRef`; the value is [passed as encrypted stack config](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/src/Sheridan.Aspire.Pulumi/README.md#secret-parameters), not written to `Pulumi.yaml`.
- A `${...}` in an environment value is literal text: it reaches the app as written. It is not read as a Pulumi expression, so use `WithReference` or an output reference to read a resource.

## Prebuilt images, entrypoints and arguments

A resource that already has an image runs it as is, without a build or a push; only projects and Dockerfile resources are built and pushed to the environment's registry.

```csharp
builder.AddContainer("cache", "docker.io/library/redis", "7.4")
    .WithEntrypoint("redis-server")          // command
    .WithArgs("--appendonly", "yes")         // args
    .WithComputeEnvironment(acaEnv);
```

- Images from a private registry other than the environment's own need registry credentials, which are not set up for you (add them with `ConfigureInfrastructure`).
- Container Apps has no secret form for arguments. A secret parameter used in `WithArgs` stays out of `Pulumi.yaml`, but is readable in the deployed app's definition; pass it as an environment variable where the image supports it.
- `WithHttpProbe` becomes a container probe. A project is probed over plain HTTP: through an HTTP endpoint on that endpoint's port, through its HTTPS endpoint on the ingress target port, because TLS ends at the ingress. `HTTP_PORTS` lists the ports of all its HTTP endpoints. Another container is probed on the endpoint's own port, with TLS when it is an HTTPS endpoint other than the one the ingress forwards to. Jobs get no probes.
- `WithReplicas(n)` runs a fixed number of replicas (1 by default). `PublishAsPulumiContainerApp` or `WithPulumiContainerAppScale` replaces it.
- `WithVolume` and `WithBindMount` are not carried over yet: they are ignored with a warning, so what the app writes there is lost on a restart.

An environment variable that can't be resolved once the infrastructure exists fails the deploy; see [Settings that can't be resolved](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/src/Sheridan.Aspire.Pulumi/README.md#settings-that-cant-be-resolved).

## Service discovery between apps

`WithReference` to another resource deployed to the same environment sets the service-discovery variables on the caller, as the official Container Apps publisher does, so `https+http://catalog-api` resolves at runtime:

```csharp
var catalog = builder.AddDotnetProject("catalog-api", "../Catalog.Api/Catalog.Api.csproj")
    .WithComputeEnvironment(acaEnv);

builder.AddDotnetProject("web", "../Web/Web.csproj")
    .WithExternalHttpEndpoints()
    .WithReference(catalog)              // services__catalog-api__http__0 and services__catalog-api__https__0
    .WithComputeEnvironment(acaEnv);
```

| Target endpoint | Value |
| --- | --- |
| HTTP or HTTPS, internal ingress (default) | `https://<app>.internal.<environment default domain>` |
| HTTP or HTTPS, external ingress (`WithExternalHttpEndpoints`) | `https://<app>.<environment default domain>` |
| Other schemes (e.g. `tcp`) | `<scheme>://<app>:<port>` |

- `<app>` is the target's container app name and the domain is the managed environment's `defaultDomain` (also for `AsExisting` environments).
- Both `services__<name>__http__0` and `services__<name>__https__0` carry an `https://` URL: the ingress is created with `allowInsecure: false`, so HTTP endpoints are upgraded to HTTPS, matching upstream's default.
- The same mapping applies to `WithReference(target.GetEndpoint("http"))`, to endpoint values in `WithEnvironment` (`GetEndpoint(...)`, `.Property(EndpointProperty.Host | Port | HostAndPort | Scheme | TargetPort)`, and `ReferenceExpression`s built from them) and to connection strings built from such endpoints; `Port` is `443` for ingress endpoints.
- Endpoints of resources that aren't deployed to this environment, and of Container Apps jobs (which have no ingress), are not mapped. The `:uri` format specifier (used by database and Redis URIs) is supported; expressions with any other, or with `:uri` around a nested expression that itself contains an endpoint, are left out.
- TLS ends at the ingress, which forwards plain HTTP to the first port in `HTTP_PORTS`. The listener settings Aspire derives from an app's own endpoints, `HTTPS_PORTS` and `Kestrel__Endpoints__<name>__Url`, are therefore not set on the container (the app keeps its own Kestrel configuration). A literal value you set yourself, e.g. `WithEnvironment("HTTPS_PORTS", "8443")`, is passed through unchanged.
- `EndpointProperty.TargetPort` is the endpoint's own target port when it has one, otherwise the ingress target port. `EndpointProperty.TlsEnabled` is `True` for every HTTP/HTTPS endpoint, because the ingress serves it over HTTPS (upstream reports the endpoint's own setting).

Limitations compared to the official publisher:

- The app has one ingress, which forwards to the first HTTP endpoint's target port. A second HTTP endpoint on a different target port gets the same ingress URL, so it reaches the first one's port; its `TargetPort` still reports its own port, which is not exposed.
- Non-HTTP endpoints get the upstream address format, but the container app is not given additional TCP port mappings yet, so those addresses are not reachable until the ports are exposed (for example with `ConfigureInfrastructure`).

## Deploying into an existing environment

`AsExisting` (alias `PublishAsExisting`) looks up a managed environment created elsewhere with `azure-native:app:getManagedEnvironment` instead of creating it (no managed environment, Log Analytics workspace or dashboard is created). Container apps and jobs, the ACR pull identity and its AcrPull assignment are still created. The environment has no registry of its own in this mode, so pair it with `WithAzureContainerRegistry` (typically an `AsExisting` registry from the ContainerRegistry package). `WithAzureLogAnalyticsWorkspace`, `WithDelegatedSubnet`, Front Door private link and `WithDashboard(true)` aren't allowed with an existing environment (they throw at generation). Container apps and jobs are created in the existing environment's region (`location` is taken from the lookup).

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var acr = builder.AddPulumiAzureContainerRegistry("acr", rg).AsExisting("sharedacr", "shared-rg");
var env = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg)
    .AsExisting("shared-env", "shared-rg")   // name, resource group of the environment
    .WithAzureContainerRegistry(acr);
```

The apps and identity are created in the resource group given to `AddPulumiAzureContainerAppEnvironment`, which can differ from the environment's. If `resourceGroupName` is omitted, that group must be `AsExisting` (otherwise generation throws), and it is also used for the lookup.

## Parameters

`AsExisting` and `PublishAsExisting` also take parameters for the name and resource group, so each environment can name its own: see [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

```csharp
resource.AsExisting(builder.AddParameter("existing-name"), builder.AddParameter("existing-group"));
```

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.AppContainers`](https://www.nuget.org/packages/Aspire.Hosting.Azure.AppContainers) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
