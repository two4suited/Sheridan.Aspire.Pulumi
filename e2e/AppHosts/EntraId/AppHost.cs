using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.EntraId;

// A web app that signs in and calls a protected API with app registrations made by Pulumi (#476). By default nothing
// here grants consent or assigns a role: the web app calls the API with its own token, which needs neither.
// E2E__AdminConsent=true grants admin consent and assigns the API's role to the apps' identity, which needs a
// deploying principal that may do that in the directory.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-entra", "dev");

// Some Azure names are shared by everyone. Set E2E__UniqueName to something of your own to deploy.
if (builder.Configuration["E2E:UniqueName"] is { Length: > 0 } uniqueName)
{
    stack.WithUniqueNames(uniqueName);
}

// East US unless set. Some subscriptions can't create every resource there.
if (builder.Configuration["E2E:Location"] is { Length: > 0 } location)
{
    stack.WithConfig("location", location);
}

// One group for the whole app, so that there is one thing to look at and to delete.
var group = builder.AddPulumiAzureResourceGroup("shared");

var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group);

// The identity the apps run with, which the web registration trusts in place of a secret.
var identity = builder.AddPulumiAzureUserAssignedIdentity("apps-identity", group);
environment.WithAcrPullIdentity(identity);

var apiRegistration = builder.AddPulumiEntraId("entra-api")
    .WithApplicationIdUri()
    .WithScope("Echo.Read", "Read the echo")
    .WithAppRole(new EntraIdAppRole("Echo.ReadAll", "Read every echo", "Read every echo.", ["Application"]));

var webRegistration = builder.AddPulumiEntraId("entra-web")
    .WithIdTokenIssuance()
    .WithRedirectUris("https://localhost:7443/signin-oidc")
    .WithApiPermissions(apiRegistration, "Echo.Read")
    .WithApiPermissions(EntraIdApi.MicrosoftGraph, EntraIdApiPermission.Delegated("User.Read"))
    .PublishWithFederatedManagedIdentityCredential(identity);

if (builder.Configuration["E2E:AdminConsent"] == "true")
{
    webRegistration.WithAdminConsent();
    apiRegistration.PublishWithAppRoleAssignment(identity, "Echo.ReadAll");
}

var backend = builder.AddDotnetProject("entra-backend", "../../EntraApp/EntraApp.csproj")
    .WithHttpEndpoint()
    .WithHttpHealthCheck("/")
    .WithReference(apiRegistration)
    .WithEnvironment("E2E__Role", "api")
    .WithComputeEnvironment(environment);

var site = builder.AddDotnetProject("entra-site", "../../EntraApp/EntraApp.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithReference(webRegistration)
    .WithReference(backend)
    .WithEnvironment("E2E__Role", "web")
    .WithComputeEnvironment(environment);

webRegistration.WithRedirectUris(site.GetEndpoint("http"), "/signin-oidc", "/signout-callback-oidc");

if (builder.ExecutionContext.IsRunMode)
{
    // The redirect URI registered above for a local run.
    site.WithHttpsEndpoint(port: 7443);
}

// E2E__ExistingApp__<TenantId|ClientId|ScopeId> name a registration made outside this stack, with the
// identifier URI api://<client id> and a scope Existing.Read.
if (builder.Configuration["E2E:ExistingApp:ClientId"] is { Length: > 0 } clientId)
{
    var existing = builder.AddPulumiExistingEntraApplication("entra-existing", builder.Configuration["E2E:ExistingApp:TenantId"]!, clientId)
        .WithApplicationIdUri($"api://{clientId}")
        .WithScope("Existing.Read", "Read", scope => scope.Id = Guid.Parse(builder.Configuration["E2E:ExistingApp:ScopeId"]!));
    webRegistration.WithApiPermissions(existing, "Existing.Read");
    site.WithReference(existing, "Existing");
}

builder.Build().Run();
