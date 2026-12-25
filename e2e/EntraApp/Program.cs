using System.Security.Claims;
using Azure.Core;
using Azure.Identity;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Identity.Web;

// One project for both ends of #476: E2E__Role=web signs users in and calls the API, E2E__Role=api checks tokens.
var builder = WebApplication.CreateBuilder(args);
var isApi = builder.Configuration["E2E:Role"] == "api";
var identity = builder.Configuration["AZURE_CLIENT_ID"];
var registered = !string.IsNullOrEmpty(builder.Configuration["AzureAd:ClientId"]);

if (registered && isApi)
{
    // An app's own token without an app role, which this API accepts: assigning one needs admin consent.
    builder.Configuration["AzureAd:AllowWebApiToBeAuthorizedByACL"] = "true";
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddMicrosoftIdentityWebApi(builder.Configuration.GetSection("AzureAd"));
}
else if (registered)
{
    var signIn = builder.Services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
        .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection("AzureAd"), cookieScheme: CookieAuthenticationDefaults.AuthenticationScheme);

    // Deployed, the app gets tokens and proves who it is with its managed identity. Locally there is none, so it
    // only signs users in, with an ID token, which needs no credential.
    if (identity is not null)
    {
        builder.Configuration["AzureAd:ClientCredentials:0:SourceType"] = "SignedAssertionFromManagedIdentity";
        builder.Configuration["AzureAd:ClientCredentials:0:ManagedIdentityClientId"] = identity;
        // The API's scope is asked for at sign-in, so that the app can call it on the user's behalf.
        signIn.EnableTokenAcquisitionToCallDownstreamApi([builder.Configuration["DownstreamApis:entra-api:Scopes:0"]!]).AddInMemoryTokenCaches();
    }
}

builder.Services.AddAuthorization();
builder.Services.AddHttpClient();
// The ingress ends TLS, and the redirect URI must say https.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

var app = builder.Build();
app.UseForwardedHeaders();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => "ok");
// The settings WithReference injected: all of them public IDs and scope names, listed so nothing else gets out.
string[] shown = ["Instance", "TenantId", "ClientId", "Scopes", "RequestAppToken"];
app.MapGet("/settings", (IConfiguration configuration) => configuration.AsEnumerable()
    .Where(s => s.Value is not null && (s.Key.StartsWith("AzureAd:") || s.Key.StartsWith("Existing:") || s.Key.StartsWith("DownstreamApis:"))
        && s.Key.Split(':').Any(part => shown.Contains(part)) && !s.Key.Contains("ClientCredentials"))
    .OrderBy(s => s.Key).ToDictionary(s => s.Key, s => s.Value));

if (registered && isApi)
{
    app.MapGet("/secure", (ClaimsPrincipal user) => Results.Json(new
    {
        audience = user.FindFirstValue("aud"),
        caller = user.FindFirstValue("appid") ?? user.FindFirstValue("azp"),
        scopes = user.FindFirstValue("scp") ?? user.FindFirstValue("http://schemas.microsoft.com/identity/claims/scope"),
        roles = user.FindAll("roles").Concat(user.FindAll(ClaimTypes.Role)).Select(c => c.Value).ToArray(),
    })).RequireAuthorization();
}
else if (registered)
{
    // Deployed, signing in ends with a call to the API on the user's behalf.
    app.MapGet("/signin", () => Results.Challenge(new() { RedirectUri = identity is null ? "/me" : "/on-behalf" }, [OpenIdConnectDefaults.AuthenticationScheme]));
    app.MapGet("/me", (ClaimsPrincipal user, ILogger<Program> logger) =>
    {
        logger.LogInformation("A user signed in");
        return user.Identity?.Name;
    }).RequireAuthorization();
}

if (registered && !isApi && identity is not null)
{
    app.MapGet("/on-behalf", async (ClaimsPrincipal user, ITokenAcquisition tokens, IHttpClientFactory clients, IConfiguration configuration, ILogger<Program> logger, CancellationToken cancellationToken) =>
    {
        string token;
        try
        {
            token = await tokens.GetAccessTokenForUserAsync([configuration["DownstreamApis:entra-api:Scopes:0"]!], user: user);
        }
        catch (MicrosoftIdentityWebChallengeUserException)
        {
            // The token cache is in memory, so a restarted app has to sign the user in again.
            return Results.Challenge(new() { RedirectUri = "/on-behalf" }, [OpenIdConnectDefaults.AuthenticationScheme]);
        }

        var (status, body) = await CallApi(clients, configuration, token, cancellationToken);
        logger.LogInformation("Call on behalf of a user: {Status} {Body}", status, body);
        return Results.Json(new { status, body });
    }).RequireAuthorization();

    // A token for the managed identity itself, which carries a role only once one is assigned to it.
    app.MapGet("/verify-identity", async (IHttpClientFactory clients, IConfiguration configuration, CancellationToken cancellationToken) =>
    {
        var credential = new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(identity));
        var token = await credential.GetTokenAsync(new TokenRequestContext([configuration["DownstreamApis:entra-apiAppOnly:Scopes:0"]!]), cancellationToken);
        var (status, body) = await CallApi(clients, configuration, token.Token, cancellationToken);
        return Results.Json(new { status, body });
    });

    // The API must refuse a call without a token and accept one with a token for it, got with no secret.
    app.MapGet("/verify", async (ITokenAcquisition tokens, IHttpClientFactory clients, IConfiguration configuration, CancellationToken cancellationToken) =>
    {
        var url = $"{configuration["services:entra-backend:http:0"]}/secure";
        using var client = clients.CreateClient();
        using var anonymous = await client.GetAsync(url, cancellationToken);
        var token = await tokens.GetAccessTokenForAppAsync(configuration["DownstreamApis:entra-apiAppOnly:Scopes:0"]!);
        using var request = new HttpRequestMessage(HttpMethod.Get, url) { Headers = { Authorization = new("Bearer", token) } };
        using var authorized = await client.SendAsync(request, cancellationToken);
        var passed = (int)anonymous.StatusCode == 401 && authorized.IsSuccessStatusCode;
        return Results.Json(new
        {
            passed,
            revision = Environment.GetEnvironmentVariable("CONTAINER_APP_REVISION"),
            anonymous = (int)anonymous.StatusCode,
            authorized = (int)authorized.StatusCode,
            body = await authorized.Content.ReadAsStringAsync(cancellationToken),
        }, statusCode: passed ? 200 : 500);
    });
}

app.Run();

static async Task<(int Status, string Body)> CallApi(IHttpClientFactory clients, IConfiguration configuration, string token, CancellationToken cancellationToken)
{
    using var client = clients.CreateClient();
    using var request = new HttpRequestMessage(HttpMethod.Get, $"{configuration["services:entra-backend:http:0"]}/secure") { Headers = { Authorization = new("Bearer", token) } };
    using var response = await client.SendAsync(request, cancellationToken);
    return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
}
