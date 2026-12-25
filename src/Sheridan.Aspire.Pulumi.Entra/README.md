# Sheridan.Aspire.Pulumi.Entra

Azure AD (Entra) app registrations provisioned by Pulumi through the `azuread` provider.

`AddPulumiAzureAdAppRegistration` provisions an `azuread:Application` and an `azuread:ServicePrincipal` in the stack it is bound to. Its outputs can feed other resources, such as the client id of your API.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Entra
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

// Same Pulumi project, so the stack name must differ (or leave WithProjectName out).
var entraStack = builder.AddPulumiStack("my-app-entra", "entra-dev")
    .WithProjectName("my-app")
    .WithOrganization("my-org")
    .WithEscEnvironment("entra/dev");   // optional: where the azuread provider credentials come from

var appRegistration = builder.AddPulumiAzureAdAppRegistration("app-registration")
    .WithPulumiStack(entraStack)
    .WithDisplayName("My API");

var api = builder.AddDotnetProject("api", "../MyApi/MyApi.csproj");

if (builder.ExecutionContext.IsPublishMode)
    api.WithEnvironment("AzureAd__ClientId", appRegistration.Resource.ClientId);
else
    api.WithEnvironment("AzureAd__ClientId", builder.Configuration["AzureAd:ClientId"]); // aspire run: your own value

builder.Build().Run();
```

## Features

- The app registration is hidden from the dashboard in [run mode](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi#readme).
- `ClientId`, `ObjectId` and `ServicePrincipalObjectId` are exposed as `PulumiOutputReference`s.
- `WithDisplayName(...)` overrides the display name (defaults to `{project}-{resource}-{stack}`).
- Because the API references the registration, the main stack's provision step is ordered after the Entra stack's deploy step automatically, and the client id resolves on the first `aspire deploy`.

## Notes

- `ClientId` and the other outputs can only be read once `aspire deploy` has created the stack. Under `aspire run` there is nothing to read, and a resource given one fails to start, so pass it only in publish mode (as above) and supply `AzureAd:ClientId` yourself (user secrets) for local runs.
- The `azuread` provider signs in as the Azure CLI does (`az login`), so no credentials are needed on your own machine. Elsewhere, such as in CI, give it some (OIDC, or a tenant, client id and secret), for example through the stack's ESC environment. Whoever signs in needs permission to create app registrations in the directory.
- Outputs are read with `pulumi stack output`, not resolved as a live Pulumi cross-stack reference.
- This is the lower-level option. For the Aspire-style API (`AddPulumiEntraId`, with `WithReference`, scopes, app roles and consent), prefer `Sheridan.Aspire.Pulumi.Azure.EntraId`.

## Learn more

- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
