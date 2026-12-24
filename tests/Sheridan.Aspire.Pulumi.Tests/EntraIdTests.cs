using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure;
using Sheridan.Aspire.Pulumi.Azure.EntraId;
using Sheridan.Aspire.Pulumi.Provisioning;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public sealed class EntraIdTests
{
    private static readonly string Tenant = Guid.NewGuid().ToString();
    private static readonly string Client = Guid.NewGuid().ToString();

    private static IDistributedApplicationBuilder NewBuilder() => DistributedApplication.CreateBuilder([]);

    private static PulumiProgram Build(IResourceBuilder<EntraIdApplicationResource> b)
    {
        var program = new PulumiProgram();
        b.Resource.Build(program, "proj", "dev");
        return program;
    }

    private static Dictionary<string, object?> Props(PulumiProgram p, string id) =>
        (Dictionary<string, object?>)((Dictionary<string, object?>)p.Resources[id]!)["properties"]!;

    private sealed class FakeIdentity(string name) : Resource(name), IPulumiManagedIdentityResource
    {
        public string PrincipalIdExpression => $"${{{Name}.principalId}}";
    }

    [Fact]
    public void Existing_application_rejects_registration_only_calls_in_both_orders()
    {
        var b = NewBuilder();
        var existing = b.AddPulumiExistingEntraApplication("e", Tenant, Client);
        Assert.Throws<InvalidOperationException>(() => existing.WithRedirectUris("https://x"));
        Assert.Throws<InvalidOperationException>(() => existing.WithOwners(Guid.NewGuid().ToString()));
        Assert.Throws<InvalidOperationException>(() => existing.WithIdTokenIssuance());
        Assert.Throws<InvalidOperationException>(() => existing.WithAppRole(new EntraIdAppRole("R", "R", "R", ["Application"])));
        Assert.Throws<InvalidOperationException>(() => existing.WithApplicationIdUri());
        Assert.Throws<InvalidOperationException>(() => existing.WithAdminConsent());
        Assert.Throws<InvalidOperationException>(() => existing.ConfigureInfrastructure((PulumiEntraIdInfrastructure _) => { }));
        existing.WithApplicationIdUri("api://custom"); // consumer metadata stays allowed

        var configured = b.AddPulumiEntraId("c").WithRedirectUris("https://x");
        Assert.Throws<InvalidOperationException>(() => configured.AsExistingApplication(Tenant, Client));
    }

    [Fact]
    public void Endpoint_redirect_uris_use_the_environment_default_domain()
    {
        var b = NewBuilder();
        var aca = b.AddPulumiAzureContainerAppEnvironment("aca", b.Rg("aca"));
        var web = b.AddContainer("web-frontend", "img").WithHttpEndpoint(targetPort: 8080).WithExternalHttpEndpoints().WithComputeEnvironment(aca);
        var entra = b.AddPulumiEntraId("web").WithRedirectUris("https://localhost:5001/cb")
            .WithRedirectUris(web.GetEndpoint("http"), "/signin-oidc", "signout-callback-oidc");
        var bare = b.AddPulumiEntraId("bare").WithRedirectUris(web.GetEndpoint("http"));
        var p = new PulumiProgram();
        entra.Resource.Build(p, "proj", "dev", b.Resources);

        var webProps = (Dictionary<string, object?>)Props(p, "webApp")["web"]!;
        var uris = ((List<object?>)webProps["redirectUris"]!).Cast<string>().ToList();
        Assert.Equal(3, uris.Count);
        Assert.Equal("https://localhost:5001/cb", uris[0]);
        Assert.StartsWith("https://web-frontend.${", uris[1], StringComparison.Ordinal);
        Assert.EndsWith(".defaultDomain}/signin-oidc", uris[1], StringComparison.Ordinal);
        Assert.EndsWith("/signout-callback-oidc", uris[2], StringComparison.Ordinal);
        Assert.DoesNotContain("webRedirectUris", p.Resources.Keys);
        Assert.DoesNotContain(".internal.", uris[1], StringComparison.Ordinal);

        var bp = new PulumiProgram();
        bare.Resource.Build(bp, "proj", "dev", b.Resources);
        Assert.EndsWith(".defaultDomain}", (string)((List<object?>)((Dictionary<string, object?>)Props(bp, "bareApp")["web"]!)["redirectUris"]!)[0]!, StringComparison.Ordinal);
    }

    [Fact]
    public void Endpoint_redirect_uris_reject_internal_only_and_unsupported_targets()
    {
        var b = NewBuilder();
        var aca = b.AddPulumiAzureContainerAppEnvironment("aca", b.Rg("aca"));
        var internalOnly = b.AddContainer("internal-app", "img").WithHttpEndpoint(targetPort: 80).WithComputeEnvironment(aca);
        var e1 = b.AddPulumiEntraId("e1").WithRedirectUris(internalOnly.GetEndpoint("http"), "/cb");
        Assert.Throws<InvalidOperationException>(() => e1.Resource.Build(new PulumiProgram(), "proj", "dev", b.Resources));
    }

    [Fact]
    public void Endpoint_redirect_uris_need_a_supported_compute_environment_and_a_new_registration()
    {
        var b = NewBuilder();
        var orphan = b.AddContainer("orphan", "img").WithHttpEndpoint(targetPort: 80);
        var entra = b.AddPulumiEntraId("web").WithRedirectUris(orphan.GetEndpoint("http"), "/cb");
        Assert.Throws<InvalidOperationException>(() => entra.Resource.Build(new PulumiProgram(), "proj", "dev", b.Resources));
        Assert.Throws<InvalidOperationException>(() =>
            b.AddPulumiExistingEntraApplication("e", Tenant, Client).WithRedirectUris(orphan.GetEndpoint("http"), "/cb"));
    }

    [Fact]
    public void Scope_and_role_ids_are_stable_and_distinct_unless_they_share_a_value()
    {
        var b = NewBuilder();
        var a1 = b.AddPulumiEntraId("api").WithScope("Orders.Read", "Read").WithAppRole(new EntraIdAppRole("Orders.Read", "Read", "Read", ["Application"]));
        var a2 = NewBuilder().AddPulumiEntraId("api").WithScope("Orders.Read", "Read");
        var a2Again = NewBuilder().AddPulumiEntraId("api").WithScope("Orders.Read", "Read");
        Assert.Equal(a2.Resource.GetScopeId("Orders.Read"), a2Again.Resource.GetScopeId("Orders.Read"));
        Assert.Equal(a1.Resource.GetScopeId("Orders.Read"), a1.Resource.GetRoleId("Orders.Read"));
        a1.WithScope("Orders.Write", "Write").WithAppRole(new EntraIdAppRole("Orders.Admin", "Admin", "Admin", ["Application"]));
        // Existing assignments of a deployed role refer to it by ID, so adding a scope must not change it.
        var roleOnly = NewBuilder().AddPulumiEntraId("api").WithAppRole(new EntraIdAppRole("Orders.Read", "Read", "Read", ["Application"]));
        Assert.Equal(roleOnly.Resource.GetRoleId("Orders.Read"), a1.Resource.GetRoleId("Orders.Read"));
        Assert.NotEqual(a1.Resource.GetScopeId("Orders.Write"), a1.Resource.GetRoleId("Orders.Admin"));
        var explicitId = Guid.NewGuid();
        var a3 = b.AddPulumiEntraId("api3").WithScope("S", "d", s => s.Id = explicitId);
        Assert.Equal(explicitId, a3.Resource.GetScopeId("S"));
    }

    [Fact]
    public void Scope_and_role_with_the_same_value_are_emitted_as_the_provider_requires()
    {
        var id = Guid.NewGuid();
        var app = Props(Build(NewBuilder().AddPulumiEntraId("api")
            .WithScope("Orders.Read", "Read your orders", s => s.AdminConsentDisplayName = "Read orders (admin)")
            .WithAppRole(new EntraIdAppRole("Orders.Read", "Read all orders", "Read the orders of everyone.", ["Application"]) { Id = id })), "apiApp");
        var scope = (Dictionary<string, object?>)((List<object?>)((Dictionary<string, object?>)app["api"]!)["oauth2PermissionScopes"]!)[0]!;
        var role = (Dictionary<string, object?>)((List<object?>)app["appRoles"]!)[0]!;

        // terraform-provider-azuread, applicationValidateRolesScopes.
        Assert.Equal(id.ToString(), scope["id"]);
        Assert.Equal(role["id"], scope["id"]);
        Assert.Equal(role["displayName"], scope["adminConsentDisplayName"]);
        Assert.Equal(role["description"], scope["adminConsentDescription"]);
        Assert.Equal(role["enabled"], scope["enabled"]);
        Assert.Equal("Read your orders", scope["userConsentDescription"]);
    }

    [Fact]
    public void Scope_and_role_with_the_same_value_but_different_ids_or_state_throw()
    {
        static EntraIdAppRole Role(Guid? id = null, bool enabled = true) => new("S", "S", "S", ["Application"]) { Id = id, IsEnabled = enabled };
        var ids = NewBuilder().AddPulumiEntraId("api").WithScope("S", "d", s => s.Id = Guid.NewGuid()).WithAppRole(Role(Guid.NewGuid()));
        Assert.Contains("share one ID", Assert.Throws<InvalidOperationException>(() => Build(ids)).Message);
        var state = NewBuilder().AddPulumiEntraId("api").WithScope("S", "d").WithAppRole(Role(enabled: false));
        Assert.Contains("IsEnabled", Assert.Throws<InvalidOperationException>(() => Build(state)).Message);
    }

    [Fact]
    public void Scopes_roles_and_default_identifier_uri_are_emitted()
    {
        var b = NewBuilder();
        var api = b.AddPulumiEntraId("api").WithApplicationIdUri().WithScope("Orders.Read", "Read orders")
            .WithAppRole(new EntraIdAppRole("Orders.Write", "Write", "Write orders", ["Application"]) { IsEnabled = false })
            .WithTags("a").WithDescription("d");
        var p = Build(api);
        var app = Props(p, "apiApp");
        var scope = (Dictionary<string, object?>)((List<object?>)((Dictionary<string, object?>)app["api"]!)["oauth2PermissionScopes"]!)[0]!;
        Assert.Equal("Orders.Read", scope["value"]);
        Assert.Equal("User", scope["type"]);
        var role = (Dictionary<string, object?>)((List<object?>)app["appRoles"]!)[0]!;
        Assert.Equal(false, role["enabled"]);
        Assert.Equal("d", app["description"]);
        Assert.False(app.ContainsKey("identifierUris"));
        Assert.Equal("azuread:index/applicationIdentifierUri:ApplicationIdentifierUri", ((Dictionary<string, object?>)p.Resources["apiIdentifierUri"]!)["type"]);
        Assert.Contains("ignoreChanges", (Dictionary<string, object?>)((Dictionary<string, object?>)p.Resources["apiApp"]!)["options"]!);
    }

    [Fact]
    public void Explicit_identifier_uri_is_set_on_the_application()
    {
        var p = Build(NewBuilder().AddPulumiEntraId("api").WithApplicationIdUri("api://orders"));
        Assert.Equal("api://orders", ((List<object?>)Props(p, "apiApp")["identifierUris"]!)[0]);
        Assert.False(p.Resources.ContainsKey("apiIdentifierUri"));
    }

    [Fact]
    public void Permissions_pre_authorization_and_consent_are_emitted()
    {
        var b = NewBuilder();
        var api = b.AddPulumiEntraId("api").WithScope("Orders.Read", "Read");
        var web = b.AddPulumiEntraId("web")
            .WithApiPermissions(api, "Orders.Read")
            .WithApiPermissions(EntraIdApi.MicrosoftGraph, EntraIdApiPermission.Delegated("User.Read"), EntraIdApiPermission.Application("Mail.Send"))
            .WithAdminConsent();
        api.WithPreAuthorizedApplication(web, "Orders.Read");

        var wp = Build(web);
        var access = (List<object?>)Props(wp, "webApp")["requiredResourceAccesses"]!;
        Assert.Equal(2, access.Count);
        var graph = (Dictionary<string, object?>)access[1]!;
        Assert.Equal("00000003-0000-0000-c000-000000000000", graph["resourceAppId"]);
        var accesses = ((List<object?>)graph["resourceAccesses"]!).Cast<Dictionary<string, object?>>().ToList();
        Assert.Equal("Scope", accesses[0]["type"]);
        Assert.Contains("oauth2PermissionScopeIds", (string)accesses[0]["id"]!);
        Assert.Equal("Role", accesses[1]["type"]);
        Assert.Contains("azuread:index/servicePrincipalDelegatedPermissionGrant:ServicePrincipalDelegatedPermissionGrant", wp.Resources.Values.Select(v => (string)((Dictionary<string, object?>)v!)["type"]!));
        Assert.Contains("azuread:index/appRoleAssignment:AppRoleAssignment", wp.Resources.Values.Select(v => (string)((Dictionary<string, object?>)v!)["type"]!));

        var ap = Build(api);
        var pre = Props(ap, "apiPreAuthweb");
        Assert.Equal("${webApp.clientId}", pre["authorizedClientId"]);
        Assert.Single((List<object?>)pre["permissionIds"]!);
    }

    [Fact]
    public void Declaring_permissions_without_consent_grants_nothing()
    {
        var p = Build(NewBuilder().AddPulumiEntraId("web").WithApiPermissions(EntraIdApi.MicrosoftGraph, EntraIdApiPermission.Delegated("User.Read")));
        Assert.DoesNotContain(p.Resources.Keys, k => k.Contains("Consent") || k.Contains("RoleGrant"));
    }

    [Fact]
    public void Federated_credential_and_role_assignment_trust_the_identity()
    {
        var b = NewBuilder();
        var id = b.AddResource(new FakeIdentity("mi"));
        var api = b.AddPulumiEntraId("api")
            .WithAppRole(new EntraIdAppRole("Orders.Read", "Read", "Read", ["Application"]))
            .PublishWithFederatedManagedIdentityCredential(id)
            .PublishWithAppRoleAssignment(id, "Orders.Read");
        var p = Build(api);
        var fic = Props(p, "apiFic0");
        Assert.Equal("${mi.principalId}", fic["subject"]);
        Assert.Equal("api://AzureADTokenExchange", ((List<object?>)fic["audiences"]!)[0]);
        Assert.Equal("${mi.principalId}", Props(p, "apiRoleAssignment0")["principalObjectId"]);
        Assert.Throws<InvalidOperationException>(() => api.PublishWithAppRoleAssignment(id, "Nope"));
    }

    [Theory]
    [InlineData("https://login.microsoftonline.com/", "api://AzureADTokenExchange")]
    [InlineData("https://login.microsoftonline.us/", "api://AzureADTokenExchangeUSGov")]
    [InlineData("https://login.chinacloudapi.cn/", "api://AzureADTokenExchangeChina")]
    public void Token_exchange_audience_follows_the_cloud(string instance, string expected) =>
        Assert.Equal(expected, EntraIdApplicationResource.TokenExchangeAudience(instance));

    [Fact]
    public void Overlay_lists_only_this_registrations_federated_credentials()
    {
        var b = NewBuilder();
        string[]? seen = null;
        var app = b.AddPulumiEntraId("app").ConfigureInfrastructure(i => seen = [.. i.FederatedIdentityCredentials.Select(c => c.Id)]);
        var p = new PulumiProgram();
        foreach (var id in new[] { "appFic0", "appFic12", "appFicOtherFic0" })
            p.Resources[id] = new Dictionary<string, object?> { ["type"] = "azuread:index/applicationFederatedIdentityCredential:ApplicationFederatedIdentityCredential" };
        app.Resource.ApplyInfrastructureCallbacks(p);

        Assert.Equal(["appFic0", "appFic12"], seen!.Order());
    }

    [Fact]
    public async Task Overlay_can_edit_and_new_properties_are_emitted()
    {
        var b = NewBuilder();
        var app = b.AddPulumiEntraId("app").WithTags("t1").WithServiceManagementReference("ref")
            .ConfigureInfrastructure(i => i.Application.Set("notes", "n"));
        var p = Build(app);
        app.Resource.ApplyInfrastructureCallbacks(p);
        var props = Props(p, "appApp");
        Assert.Equal("ref", props["serviceManagementReference"]);
        Assert.Equal("n", props["notes"]);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task WithReference_injects_downstream_apis_scopes_and_managed_identity_for_dotnet_projects()
    {
        var b = NewBuilder();
        var stack = b.AddPulumiStack("s", "dev");
        var api = b.AddPulumiEntraId("orders-api").WithPulumiStack(stack).WithApplicationIdUri("api://orders").WithScope("Orders.Read", "Read").WithScope("Orders.Write", "Write");
        var web = b.AddPulumiEntraId("web").WithPulumiStack(stack).WithApiPermissions(api, "Orders.Read").WithFederatedManagedIdentityCredential(Client);

        var webProject = b.AddResource(new ProjectResource("webapp"));
        var env = await EnvironmentVariablesAsync(webProject, x => x.WithReference(web));
        Assert.Equal("api://orders/Orders.Read", env["DownstreamApis__orders-api__Scopes__0"]);
        Assert.Equal("api://orders/.default", env["DownstreamApis__orders-apiAppOnly__Scopes__0"]);
        Assert.Equal("true", env["DownstreamApis__orders-apiAppOnly__RequestAppToken"]);
        Assert.Equal(Client, env["ManagedIdentityClientId"]);

        var apiProject = b.AddResource(new ProjectResource("apiapp"));
        var apiEnv = await EnvironmentVariablesAsync(apiProject, x => x.WithReference(api));
        Assert.Equal("Orders.Read Orders.Write", apiEnv["AzureAd__Scopes"]);

        var custom = await EnvironmentVariablesAsync(b.AddResource(new ProjectResource("p3")), x => x.WithReference(web, "Entra", "Apis"));
        Assert.Contains("Entra__ClientId", custom.Keys);
        Assert.Contains("Apis__orders-api__Scopes__0", custom.Keys);
    }

    [Fact]
    public async Task WithReference_treats_AddDotnetProject_resources_as_dotnet_projects()
    {
        var b = NewBuilder();
        var web = b.AddPulumiEntraId("web").WithPulumiStack(b.AddPulumiStack("s", "dev")).WithScope("S", "d");
        var env = await EnvironmentVariablesAsync(b.AddDotnetProject("webapp", TestProjects.Create("EntraWeb.csproj")), x => x.WithReference(web));
        Assert.Contains("AzureAd__ClientId", env.Keys);
        Assert.Equal("S", env["AzureAd__Scopes"]);
    }

    [Fact]
    public async Task WithReference_uses_an_explicit_connection_name_on_non_dotnet_resources()
    {
        var b = NewBuilder();
        var web = b.AddPulumiEntraId("web").WithPulumiStack(b.AddPulumiStack("s", "dev"));
        var env = await EnvironmentVariablesAsync(b.AddContainer("c", "img"), x => x.WithReference(web, "AUTH"));
        Assert.Equal(["AUTH_ClientId", "AUTH_Instance", "AUTH_TenantId"], env.Keys.Order(StringComparer.Ordinal));

        var unnamed = await EnvironmentVariablesAsync(b.AddContainer("d", "img"), x => x.WithReference(web, null));
        Assert.Contains("WEB_ClientId", unnamed.Keys);
    }

    [Fact]
    public async Task WithReference_on_non_dotnet_resources_only_injects_prefixed_basics()
    {
        var b = NewBuilder();
        var web = b.AddPulumiEntraId("web").WithPulumiStack(b.AddPulumiStack("s", "dev")).WithScope("S", "d");
        var env = await EnvironmentVariablesAsync(b.AddContainer("d", "img"), x => x.WithReference(web));
        Assert.Contains("WEB_ClientId", env.Keys);
        Assert.DoesNotContain(env.Keys, k => k.Contains("Scopes", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_mode_WithReference_does_not_throw_and_reads_ids_from_configuration()
    {
        var b = DistributedApplication.CreateBuilder(new DistributedApplicationOptions { Args = [] });
        var api = b.AddPulumiEntraId("orders-api").WithScope("Orders.Read", "Read");
        var explicitApi = b.AddPulumiEntraId("billing-api").WithApplicationIdUri("api://billing").WithScope("Pay", "Pay");
        var existingApi = b.AddPulumiExistingEntraApplication("ex-api", Guid.NewGuid().ToString(), Client).WithScope("Read", "Read", s => s.Id = Guid.NewGuid());
        var web = b.AddPulumiEntraId("web").WithApiPermissions(api, "Orders.Read").WithApiPermissions(explicitApi, "Pay")
            .WithApiPermissions(existingApi, "Read").WithScope("S", "d").WithFederatedManagedIdentityCredential(Client); // never bound to a stack

        var bare = await EnvironmentVariablesAsync(b.AddResource(new ProjectResource("bare")), x => x.WithReference(web), DistributedApplicationOperation.Run);
        Assert.Equal("https://login.microsoftonline.com/", bare["AzureAd__Instance"]);
        Assert.DoesNotContain("AzureAd__TenantId", bare.Keys);
        Assert.DoesNotContain("AzureAd__ClientId", bare.Keys);
        Assert.Equal("S", bare["AzureAd__Scopes"]);
        Assert.Equal(Client, bare["ManagedIdentityClientId"]);
        Assert.DoesNotContain(bare.Keys, k => k.StartsWith("DownstreamApis__orders-api", StringComparison.Ordinal)); // no client ID until deployed
        Assert.Equal("api://billing/Pay", bare["DownstreamApis__billing-api__Scopes__0"]);
        Assert.Equal($"api://{Client}/Read", ((ReferenceExpression)bare["DownstreamApis__ex-api__Scopes__0"]).ValueExpression);

        // Several provisioned registrations: the shared AzureAd section is ambiguous, only per-registration keys apply.
        b.Configuration["AzureAd:ClientId"] = "shared";
        Assert.DoesNotContain("AzureAd__ClientId", await EnvironmentVariablesAsync(b.AddResource(new ProjectResource("amb")), x => x.WithReference(web), DistributedApplicationOperation.Run));
        b.Configuration["Entra:web:TenantId"] = Tenant;
        b.Configuration["Entra:web:ClientId"] = Client;
        var configured = await EnvironmentVariablesAsync(b.AddResource(new ProjectResource("configured")), x => x.WithReference(web), DistributedApplicationOperation.Run);
        Assert.Equal(Tenant, configured["AzureAd__TenantId"]);
        Assert.Equal(Client, configured["AzureAd__ClientId"]);

        var custom = await EnvironmentVariablesAsync(b.AddResource(new ProjectResource("custom")), x => x.WithReference(web, "Entra"), DistributedApplicationOperation.Run);
        Assert.Equal(Client, custom["Entra__ClientId"]);
        var container = await EnvironmentVariablesAsync(b.AddContainer("c", "img"), x => x.WithReference(web), DistributedApplicationOperation.Run);
        Assert.Equal(Client, container["WEB_ClientId"]);
        Assert.Equal(Tenant, container["WEB_TenantId"]);
    }

    [Fact]
    public async Task Run_mode_single_registration_reads_the_connection_section_and_existing_ids_are_fixed()
    {
        var b = DistributedApplication.CreateBuilder(new DistributedApplicationOptions { Args = [] });
        var web = b.AddPulumiEntraId("web");
        b.Configuration["AzureAd:ClientId"] = Client;
        var env = await EnvironmentVariablesAsync(b.AddResource(new ProjectResource("p")), x => x.WithReference(web), DistributedApplicationOperation.Run);
        Assert.Equal(Client, env["AzureAd__ClientId"]);

        var existing = b.AddPulumiExistingEntraApplication("ex", Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        var fixedEnv = await EnvironmentVariablesAsync(b.AddResource(new ProjectResource("fixed")), x => x.WithReference(existing), DistributedApplicationOperation.Run);
        Assert.Equal(existing.Resource.ExistingClientId, fixedEnv["AzureAd__ClientId"]);
    }

    [Fact]
    public void Entra_registrations_are_hidden_in_run_mode_only()
    {
        static bool Hidden(IResource r) => r.TryGetLastAnnotation<ResourceSnapshotAnnotation>(out var a) && a.InitialSnapshot.IsHidden;
        var run = DistributedApplication.CreateBuilder(new DistributedApplicationOptions { Args = [] });
        Assert.True(Hidden(run.AddPulumiEntraId("web").Resource));
        Assert.True(Hidden(run.AddPulumiExistingEntraApplication("ex", Tenant, Client).Resource));
        var publish = DistributedApplication.CreateBuilder(new DistributedApplicationOptions { Args = ["--operation", "publish", "--output-path", Path.GetTempPath()] });
        Assert.False(Hidden(publish.AddPulumiEntraId("web").Resource));
    }

    private static async Task<Dictionary<string, object>> EnvironmentVariablesAsync<T>(IResourceBuilder<T> rb, Func<IResourceBuilder<T>, IResourceBuilder<T>> configure,
        DistributedApplicationOperation operation = DistributedApplicationOperation.Publish)
        where T : IResourceWithEnvironment
    {
        configure(rb);
        var env = new Dictionary<string, object>();
        var ctx = new EnvironmentCallbackContext(new DistributedApplicationExecutionContext(operation), env);
        foreach (var a in rb.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>()) await a.Callback(ctx);
        return env;
    }
}
