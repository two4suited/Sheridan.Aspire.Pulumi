using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Core;
using Azure.Identity;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace TestApi;

/// <summary>Sign-ins with no secret: as the app's user-assigned identity, and from it as identities that trust it.</summary>
internal static class IdentityChecks
{
    private static readonly TokenRequestContext Management = new(["https://management.azure.com/.default"]);

    /// <summary>The app's own token is for the identity that the AppHost gave it.</summary>
    public static async Task AppAsync(IConfiguration configuration, CancellationToken cancellationToken)
    {
        var token = await AppIdentity(configuration).GetTokenAsync(Management, cancellationToken);
        Expect(configuration["E2E:IdentityPrincipalId"], token);
    }

    /// <summary>
    /// The client id of the app's registration arrived. Deployed, the app's identity also gets a token for that
    /// registration, which Microsoft must have signed for that audience. It needs no consent, role or secret.
    /// </summary>
    public static async Task AppRegistrationAsync(IConfiguration configuration, CancellationToken cancellationToken)
    {
        var clientId = configuration["AzureAd:ClientId"];
        if (!Guid.TryParse(clientId, out _))
        {
            throw new InvalidOperationException("AzureAd__ClientId is not a client id.");
        }

        // Locally there is no managed identity.
        if (string.IsNullOrEmpty(configuration["AZURE_CLIENT_ID"]))
        {
            return;
        }

        var token = await AppIdentity(configuration).GetTokenAsync(new TokenRequestContext([$"{clientId}/.default"]), cancellationToken);
        var tenant = new JsonWebToken(token.Token).GetClaim("tid").Value;
        var metadata = await new ConfigurationManager<OpenIdConnectConfiguration>(
            $"https://login.microsoftonline.com/{Guid.Parse(tenant)}/.well-known/openid-configuration",
            new OpenIdConnectConfigurationRetriever()).GetConfigurationAsync(cancellationToken);
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token.Token, new TokenValidationParameters
        {
            ValidAudiences = [clientId, $"api://{clientId}"],
            // A version 1 token, which is what a registration gets unless it asks for version 2.
            ValidIssuers = [$"https://sts.windows.net/{tenant}/", metadata.Issuer],
            IssuerSigningKeys = metadata.SigningKeys,
        });
        if (!result.IsValid)
        {
            throw new InvalidOperationException($"The token for the registration is not valid: {result.Exception.GetType().Name}");
        }
    }

    /// <summary>
    /// Signs in, with a token of the app's own issuer, as each identity that has a federated credential for it.
    /// </summary>
    public static async Task FederationAsync(IConfiguration configuration, CancellationToken cancellationToken)
    {
        var targets = configuration.GetSection("E2E:Federated").GetChildren().ToList();
        if (targets.Count == 0)
        {
            throw new InvalidOperationException("E2E:Federated names no identity.");
        }

        foreach (var target in targets)
        {
            var credential = new ClientAssertionCredential(configuration["E2E:TenantId"], target["ClientId"],
                () => Issuer.Token(configuration["E2E:Issuer"]!, "e2e"));
            try
            {
                Expect(target["PrincipalId"], await credential.GetTokenAsync(Management, cancellationToken));
            }
            catch (AuthenticationFailedException ex)
            {
                // Entra's code says why. The message before it doesn't.
                throw new InvalidOperationException($"Sign-in as '{target.Key}' failed: {Regex.Match(ex.ToString(), "AADSTS[0-9]+").Value}");
            }
        }
    }

    private static ManagedIdentityCredential AppIdentity(IConfiguration configuration) =>
        new(ManagedIdentityId.FromUserAssignedClientId(configuration["AZURE_CLIENT_ID"]));

    // The token's "oid" is the principal id of who signed in.
    private static void Expect(string? principalId, AccessToken token)
    {
        var payload = token.Token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        var json = Encoding.UTF8.GetString(Convert.FromBase64String(payload.PadRight((payload.Length + 3) / 4 * 4, '=')));
        using var claims = JsonDocument.Parse(json);
        var actual = claims.RootElement.GetProperty("oid").GetString();
        if (principalId is null || !string.Equals(actual, principalId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The token is not for the expected identity.");
        }
    }
}
