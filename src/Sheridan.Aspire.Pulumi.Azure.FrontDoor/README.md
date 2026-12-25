# Sheridan.Aspire.Pulumi.Azure.FrontDoor

Azure Front Door in front of your Container Apps or App Service apps, provisioned by Pulumi.

`AddPulumiFrontDoor` provisions a global `Standard_AzureFrontDoor` profile and, for each origin you add, an endpoint, origin group, origin and a `/*` route, matching the official generated Bicep. Each origin gets its own `*.azurefd.net` URL.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.FrontDoor
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers
var api = builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithExternalHttpEndpoints()
    .WithComputeEnvironment(acaEnv);

var frontDoor = builder.AddPulumiFrontDoor("frontdoor", rg)
    .WithOrigin(api)
    .ConfigureInfrastructure(infra =>
        infra.GetRoute("api").Set("patternsToMatch", new[] { "/api/*" }));

// Pass the profile's resource ID to an app (IdOutputReference needs the Front Door bound to a stack).
// Publish mode only: stack outputs can't be resolved by `aspire run`.
frontDoor.WithPulumiStack(stack);
if (builder.ExecutionContext.IsPublishMode)
    api.WithEnvironment("FRONTDOOR_PROFILE_ID", frontDoor.Resource.IdOutputReference);

builder.Build().Run();
```

## Features

- The health probe path comes from the origin's `EndpointProbeAnnotation` (default `/`). The probe is always a `GET` over HTTPS, also for an `http` endpoint, since Container Apps and App Service redirect HTTP and Front Door's default `HEAD` gets 405 from an endpoint mapped for `GET`; routes are HTTPS-only with HTTPS redirect.
- `GetEndpointUrl("api")` returns the Front Door URL for an origin, also output as `{frontdoor}{origin}EndpointUrl`.
- `IdOutputReference` is the profile's Azure resource ID, also output as `{frontdoor}Id` (for app environment variables and consumers in another stack). It can't be assigned to a resource property; to add a dependent resource such as a diagnostic setting in the same stack, use `infra.CdnProfile.Ref("id")` in `ConfigureInfrastructure`. It is upstream's `AzureFrontDoorResource.Id` under a different name, because `Id` is the Pulumi identifier here. It is the ARM resource ID, not the GUID Front Door sends in the `X-Azure-FDID` header.
- `ConfigureInfrastructure` exposes `Profile` and `GetEndpoint/GetOriginGroup/GetOrigin/GetRoute(originName)`.

## Private Link to Container Apps

```csharp
acaEnv.WithAzureFrontDoorPrivateLink(frontDoor);
```

Disables public network access on the Container Apps environment, switches the profile to `Premium_AzureFrontDoor`, and gives each origin hosted in that environment a `sharedPrivateLinkResource` (group `managedEnvironments`, `enforceCertificateNameCheck`). The private endpoint uses the environment's region; if Front Door Private Link isn't available there, override `sharedPrivateLinkResource.privateLinkLocation` in `ConfigureInfrastructure`. Front Door creates the connection as **Pending**: approve it on the environment in the portal or with `az network private-endpoint-connection approve`. Unlike upstream, there is no automatic region remapping.

## Private Link to App Service

```csharp
appSvcEnv.WithAzureFrontDoorPrivateLink(frontDoor);
```

Mirrors upstream's App Service support. Sets `publicNetworkAccess: Disabled` on every workload website in the environment (the dashboard site is unchanged; use `WithDashboard(false)` if you don't need it), switches the profile to `Premium_AzureFrontDoor`, and gives each origin a `sharedPrivateLinkResource` targeting **its own website** (group `sites`, the website's region), since Front Door can't target the plan. Front Door creates each connection as **Pending**: approve it on every website in the portal or with `az network private-endpoint-connection approve`; there is no auto-approval. `WithReference` still resolves to website hostnames. Deployment slots aren't modelled by this package.

## Notes

- Origins must be hosted by a Container Apps or App Service environment in the **same Pulumi stack** and need an external HTTP(S) endpoint.
- Not ported: custom domains, WAF/security policies, rule sets, non-Aspire origins and Bicep's `uniqueString` names.

## Existing resources

`AsExisting` / `PublishAsExisting` look the profile up; the endpoints, origin groups, origins and routes of your origins are still created in it. Private Link origins need it to be Premium.

```csharp
builder.AddPulumiFrontDoor("door", rg)
    .AsExisting("shared-afd", "shared-rg");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.FrontDoor`](https://www.nuget.org/packages/Aspire.Hosting.Azure.FrontDoor) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
