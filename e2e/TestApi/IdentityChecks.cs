using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Core;
using Azure.Identity;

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
