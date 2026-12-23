using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Sheridan.Aspire.Pulumi.Azure.Kubernetes;

/// <summary>
/// The temporary TLS secrets of gateways whose certificate cert-manager issues. They are created with <c>kubectl create</c>, not by the
/// Pulumi program: cert-manager overwrites them, and a secret that exists, such as one holding an issued certificate, must stay as it is.
/// </summary>
internal static class TlsPlaceholder
{
    /// <summary>A <c>kubernetes.io/tls</c> secret, as JSON, holding a new self-signed certificate for <paramref name="host"/>.</summary>
    public static string Manifest(string name, string @namespace, string host)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=aspire-placeholder", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(host);
        request.CertificateExtensions.Add(names.Build());
        // One day, so that cert-manager sees a certificate that is due for renewal.
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));

        static string Data(string pem) => Convert.ToBase64String(Encoding.ASCII.GetBytes(pem));
        // JsonObject rather than serializing a type: a file-based AppHost has reflection-based serialization disabled.
        return new JsonObject
        {
            ["apiVersion"] = "v1",
            ["kind"] = "Secret",
            ["metadata"] = new JsonObject { ["name"] = name, ["namespace"] = @namespace },
            ["type"] = "kubernetes.io/tls",
            ["data"] = new JsonObject
            {
                ["tls.crt"] = Data(certificate.ExportCertificatePem()),
                ["tls.key"] = Data(key.ExportPkcs8PrivateKeyPem()),
            },
        }.ToJsonString();
    }

    /// <summary>Creates each secret that doesn't exist. A failure is a warning, because the rest of the deployment doesn't depend on it.</summary>
    public static async Task CreateMissingAsync(
        IReadOnlyDictionary<string, string> secrets, string @namespace,
        Func<string[], CancellationToken, Task<(int ExitCode, string Output)>> kubectl, ILogger logger, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("aspire-tls").FullName; // only the user can read it
        try
        {
            foreach (var (name, host) in secrets)
            {
                var file = Path.Combine(directory, "secret.json");
                await File.WriteAllTextAsync(file, Manifest(name, @namespace, host), cancellationToken);

                int exit;
                string output;
                try
                {
                    // 'create', never 'apply': it fails when the secret exists instead of overwriting it.
                    (exit, output) = await kubectl(["create", "--filename", file], cancellationToken);
                }
                catch (CommandLineToolNotFoundException)
                {
                    logger.LogWarning("kubectl is not installed; not creating the temporary TLS secrets ({Secrets}). Unless they exist, create them by hand, or no certificate is issued.",
                        string.Join(", ", secrets.Keys));
                    return;
                }

                if (exit == 0)
                    logger.LogInformation("Created a temporary TLS secret '{Secret}'; cert-manager replaces it once '{Host}' resolves to the gateway.", name, host);
                else if (output.Contains("AlreadyExists", StringComparison.Ordinal))
                    logger.LogInformation("The TLS secret '{Secret}' exists and is left as it is.", name);
                else
                    logger.LogWarning("Could not create the temporary TLS secret '{Secret}'; unless it exists, no certificate is issued: {Output}", name, output);
            }
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }
}
