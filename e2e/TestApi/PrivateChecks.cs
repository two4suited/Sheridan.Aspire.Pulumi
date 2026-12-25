using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Azure.Containers.ContainerRegistry;
using Azure.Identity;

namespace TestApi;

/// <summary>What AppHosts/Private checks beyond the round trips.</summary>
internal static partial class PrivateChecks
{
    /// <summary>
    /// Every resource named in E2E:Private resolves to an address of the virtual network, so its round trip went
    /// through the private endpoint.
    /// </summary>
    public static async Task AddressesAsync(IConfiguration configuration, CancellationToken cancellationToken)
    {
        var wrong = new List<string>();
        var names = (configuration["E2E:Private"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (names.Length == 0)
        {
            throw new InvalidOperationException("E2E:Private names nothing to check.");
        }

        foreach (var name in names)
        {
            var value = name == "registry" ? configuration["E2E:Registry"] : configuration.GetConnectionString(name);
            var host = AzureHost().Match(value ?? "").Value;
            if (host.Length == 0)
            {
                wrong.Add($"{name} has no Azure host name");
                continue;
            }

            var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cancellationToken);
            // The network of AppHosts/Private is 10.1.0.0/16.
            if (addresses.Length == 0 || !addresses.All(a => a.GetAddressBytes() is [10, 1, ..]))
            {
                wrong.Add($"{name} resolves to {string.Join(", ", addresses.AsEnumerable())}");
            }
        }

        if (wrong.Count > 0)
        {
            throw new InvalidOperationException($"Not private: {string.Join("; ", wrong)}.");
        }
    }

    /// <summary>Pushes a manifest to a repository of its own, reads it back and deletes it.</summary>
    public static async Task RegistryAsync(string endpoint, CancellationToken cancellationToken)
    {
        var repository = $"e2e{Guid.NewGuid():N}";
        var client = new ContainerRegistryContentClient(new Uri($"https://{endpoint}"), repository, new DefaultAzureCredential(),
            new ContainerRegistryClientOptions { Audience = ContainerRegistryAudience.AzureResourceManagerPublicCloud });

        var config = await client.UploadBlobAsync(BinaryData.FromString("{}"), cancellationToken);
        var manifest = BinaryData.FromString(
            $$"""{"schemaVersion":2,"mediaType":"application/vnd.oci.image.manifest.v1+json","config":{"mediaType":"application/vnd.oci.image.config.v1+json","digest":"{{config.Value.Digest}}","size":2},"layers":[]}""");
        var pushed = await client.SetManifestAsync(manifest, "e2e", ManifestMediaType.OciImageManifest, cancellationToken);
        await Cleanup.ThenDeleteAsync(
            async () =>
            {
                var read = await client.GetManifestAsync("e2e", cancellationToken);
                if (read.Value.Digest != pushed.Value.Digest)
                {
                    throw new InvalidOperationException("Read back another manifest.");
                }
            },
            token => client.DeleteManifestAsync(pushed.Value.Digest, token));
    }

    [GeneratedRegex(@"[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)*\.(core\.windows\.net|servicebus\.windows\.net|database\.windows\.net|database\.azure\.com|documents\.azure\.com|vault\.azure\.net|azurecr\.io)")]
    private static partial Regex AzureHost();
}
