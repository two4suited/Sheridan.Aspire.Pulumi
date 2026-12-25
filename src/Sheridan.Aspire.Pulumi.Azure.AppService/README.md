# Sheridan.Aspire.Pulumi.Azure.AppService

Azure App Service environment provisioned by Pulumi, a drop-in for `AddAzureAppServiceEnvironment`.

`AddPulumiAzureAppServiceEnvironment` is a compute environment that deploys your projects as web apps on an App Service plan, with a registry, identities and optional dashboard and Application Insights.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.AppService
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var appSvc = builder.AddPulumiAzureAppServiceEnvironment("appsvc", rg)
    .WithSku("P1V3", "Premium")
    .WithDashboard(false);

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithExternalHttpEndpoints()
    .WithComputeEnvironment(appSvc);

builder.Build().Run();
```

## Features

- The environment is hidden from the dashboard in [run mode](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi#readme).
- `WithSku(skuName, skuTier)` sets the App Service plan SKU (default P0V3 / Premium).
- `WithDashboard` enables or disables the Aspire dashboard site (default enabled).
- With the dashboard on, each web app is set up as the official integration does it, so that its telemetry reaches the dashboard: it runs as [`SITECONTAINERS`](https://learn.microsoft.com/azure/app-service/overview-sidecar) (the image is in a `main` site container), App Service adds the Aspire telemetry sidecar (`WEBSITE_ENABLE_ASPIRE_OTEL_SIDECAR`), the app exports to it on `http://localhost:6001`, the sidecar sends on to the dashboard with the apps' managed identity, and the dashboard's identity is given `Website Contributor` on the site.
- **These apps get no sidecar.** They run as `DOCKER|<image>`, as with the dashboard off, and the deploy warns that their telemetry is not expected to reach the dashboard:
  - function apps;
  - apps with a `DOCKER_REGISTRY_SERVER_*` setting, from the app or from `ConfigureInfrastructure`, because a site container does not use those settings;
  - apps outside the public Azure cloud or in an App Service Environment, where Microsoft does [not support sidecars yet](https://learn.microsoft.com/azure/app-service/migrate-sidecar-multi-container-apps). The cloud is read from `azure-native:environment`, `ARM_ENVIRONMENT` or `AZURE_ENVIRONMENT`; for one chosen only through the Azure CLI or ESC, set `azure-native:environment` or use `WithDashboard(false)`;
  - apps whose `siteConfig.linuxFxVersion` a `ConfigureInfrastructure` callback sets to something other than `DOCKER|<image>`.
- **Upgrading a deployed environment with the dashboard on:** the next deploy changes each web app in place from `DOCKER|<image>` to `SITECONTAINERS`, creates its `main` site container and role assignment, and changes its app settings. Expect a restart and a short outage of each app while this happens. **If the deploy fails between those steps, an app can stay down** until a deploy succeeds. The role assignments come after every app, so a refused role fails the deploy but leaves the apps running. The deployer must be allowed to assign `Website Contributor`; check this first if its right to assign roles is limited to certain roles (`AcrPull` and `Reader` were enough before). With `WithDashboard(false)` the apps are not switched.
- **Turning the dashboard off again takes each app down briefly** (5 to 20 seconds when tried on Azure): the deploy removes the `main` site containers before it switches the sites back to `DOCKER|<image>`. If the deploy fails in between (an image push, for example), the apps will likely stay down until a deploy succeeds.
- `ConfigureInfrastructure` callbacks that set `siteConfig.linuxFxVersion` to another `DOCKER|<image>`, `siteConfig.appCommandLine`, the `WEBSITES_PORT` setting or the registry identity on the site keep working: the site container takes them over. A callback can also change the container itself, with `GetSiteContainer("api").Set("startUpCommand", "...")`, which wins.
- App Service mounts its own storage over `/home`, which hides files that the image has there. Set `WEBSITES_ENABLE_APP_SERVICE_STORAGE` to `false` on such an app; what it writes to `/home` is then lost on a restart. The package sets this only for function apps. Microsoft's pages disagree on what App Service does when the setting is missing (on a P1V3 plan on 2026-12-24 it mounted its storage), so set it to `true` or `false` when an app depends on `/home`.
- App Service allows no hyphen in an app setting's name. A connection string named with one (`my-db`) is set under its portable name (`ConnectionStrings__my_db`), which the Aspire client integrations read; other code has to read that name (`my_db`). Any other such setting fails the publish: `WithReference` to an app or endpoint puts the resource's name in the setting (`services__api-service__http__0`), so name a referenced app without hyphens.
- An app setting that the app sets itself (`WithEnvironment`) wins over the one this package would add, such as `WEBSITES_PORT`, `AZURE_CLIENT_ID` or `OTEL_EXPORTER_OTLP_ENDPOINT`. An app with its own `OTEL_EXPORTER_OTLP_ENDPOINT` sends its telemetry there, not to the dashboard.
- `WithAzureApplicationInsights` wires the environment to Application Insights. An app that sets `APPLICATIONINSIGHTS_CONNECTION_STRING` itself, such as with `WithReference(insights)`, keeps its own value.
- A container with a prebuilt image (`AddContainer("web", "docker.io/library/nginx", "1.29")`) runs that image as is; only projects and Dockerfile resources are built and pushed to the environment's registry. The environment's identity is used to pull built images and images on an Azure Container Registry (grant it `AcrPull` there); other private registries need `DOCKER_REGISTRY_SERVER_*` app settings. With the dashboard on, an app with those settings gets no telemetry sidecar (see above).
- `WithEntrypoint` and `WithArgs` are not carried over yet: they are ignored with a warning. Check containers that depend on them; `AddRedis`, for example, sets its password through its arguments.
- `WithReference` between apps in the environment (and `GetEndpoint(...)`, its properties, and expressions and connection strings built from them) resolves to `https://<site>.azurewebsites.net` on port 443, for HTTP and HTTPS endpoints alike, as the official publisher does. The host name is built from the site's [composed name](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/), so it is wrong for a site you rename with `ConfigureInfrastructure`. The US Government and China domains are used when `azure-native:environment` (or `ARM_ENVIRONMENT` / `AZURE_ENVIRONMENT`) names that cloud; one chosen only through the Azure CLI or ESC is not seen. Endpoints that aren't HTTP or HTTPS, or belong to another compute environment, are left out with a warning.
- `HTTPS_PORTS` and `Kestrel__Endpoints__<name>__Url` are not set on the site, because TLS ends at the App Service front end.
- **Every web app is public.** App Service has no internal apps, so a project without `WithExternalHttpEndpoints()`, such as a backend that only a frontend calls, can still be reached from the internet at its `azurewebsites.net` address. The deploy warns about each app whose published port (that of its first HTTP endpoint) is from an endpoint that isn't external. This differs from the official integration, which refuses to publish an endpoint that isn't external. Protect such an app with authentication, or deploy it and the apps that call it to a Container Apps environment to keep it internal. (With Front Door Private Link, below, the workload apps aren't public.)
- App Service allows 100 characters in a setting name. A setting of an Aspire client integration (`Aspire__...`) that is longer is left out with a warning. A function app that references Event Hubs gets settings for every Event Hubs client: the buffered producer's is too long for a connection name over 6 characters, the producer's and consumer's over 14. An app that uses a client whose setting was left out fails when it starts. Give it a shorter connection name with `WithReference(eventHubs, connectionName: "eh")`, and use that name in the trigger's `Connection` and in the client's `Add...` call. Renaming the resource instead would rename the namespace in Azure.
- A project added with `AddPulumiAzureFunctionsProject` is created as a function app. Its image has to run as root: App Service's storage is turned off so that it does not hide the app in `/home`, and the Functions host then cannot write to `/home` as another user. Add `<ContainerUser>root</ContainerUser>` to the Functions project, or deploying fails before anything is created. Set it without a condition on the target framework. A project published with a Dockerfile has to run as root in the Dockerfile. Microsoft's own Functions images run as root.
- **Removing an app that another app calls** can make those calls fail for a short time. The deploy normally updates the calling app first and deletes the removed one afterwards, but App Service accepts the update before the new container serves. Until it does, the old container answers and still calls the deleted app (about 15 to 20 seconds in the one run measured; a slow-starting app takes longer). To avoid this, deploy twice: first change the calling app so that it no longer calls the other one, and remove its `WithReference` (and any other setting that holds the app's address), but keep the app itself. Once the calling app serves its new version, remove the app and deploy again.
- `WithReplicas` is ignored, as in the official publisher: scale the App Service plan instead.
- `WithHttpProbe` sets the site's `healthCheckPath`: the liveness probe's path when there is one, otherwise the first probe's.
- An environment variable that can't be resolved once the infrastructure exists [fails the deploy](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/src/Sheridan.Aspire.Pulumi/README.md#settings-that-cant-be-resolved).
- Other resources in the same stack can point at a web app's URL (e.g. Web PubSub event handlers).
- Reachable through `ConfigureInfrastructure`: the registry, dashboard site, Log Analytics, App Insights and identities.
- An app setting holding a secret parameter, or read from a secret stack output, is [passed as encrypted stack config](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/src/Sheridan.Aspire.Pulumi/README.md#secret-parameters), not written to `Pulumi.yaml`.
- A `${...}` in an environment value is literal text: it reaches the app as written. It is not read as a Pulumi expression, so use `WithReference` or an output reference to read a resource.

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.AppService`](https://www.nuget.org/packages/Aspire.Hosting.Azure.AppService) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Front Door Private Link

With `Sheridan.Aspire.Pulumi.Azure.FrontDoor`, `appSvc.WithAzureFrontDoorPrivateLink(frontDoor)` disables public network access (`publicNetworkAccess: Disabled`) on every workload web app in the environment (not the dashboard) and links each one to Front Door. The private endpoint connections must be approved on each website after deployment. See the [Front Door README](../Sheridan.Aspire.Pulumi.Azure.FrontDoor/README.md#private-link-to-app-service).
