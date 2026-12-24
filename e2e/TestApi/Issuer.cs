using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TestApi;

/// <summary>
/// A token issuer of the app's own, which stands in for an outside one such as GitHub Actions. Azure reads the two public
/// documents below to check what the app signs. The private key never leaves the process, and nothing hands out a token.
/// </summary>
internal static class Issuer
{
    private static readonly RSA Key = RSA.Create(2048);
    private static readonly string KeyId = Guid.NewGuid().ToString("N");

    public static void Map(WebApplication app, string issuer)
    {
        app.MapGet("/.well-known/openid-configuration", () => Results.Json(new Dictionary<string, object>
        {
            ["issuer"] = issuer,
            ["jwks_uri"] = $"{issuer}/oidc/keys",
            ["response_types_supported"] = new[] { "id_token" },
            ["subject_types_supported"] = new[] { "public" },
            ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
        }));
        app.MapGet("/oidc/keys", () =>
        {
            var key = Key.ExportParameters(includePrivateParameters: false);
            return Results.Json(new { keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = KeyId, n = Base64Url(key.Modulus!), e = Base64Url(key.Exponent!) } } });
        });
    }

    /// <summary>A token for <paramref name="subject"/>, good for five minutes.</summary>
    public static string Token(string issuer, string subject)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT", kid = KeyId });
        var claims = JsonSerializer.SerializeToUtf8Bytes(new { iss = issuer, sub = subject, aud = "api://AzureADTokenExchange", jti = Guid.NewGuid(), nbf = now - 60, iat = now, exp = now + 300 });
        var content = $"{Base64Url(header)}.{Base64Url(claims)}";
        return $"{content}.{Base64Url(Key.SignData(Encoding.ASCII.GetBytes(content), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))}";
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
