using System.Net;
using System.Net.Sockets;

namespace TestApi;

/// <summary>What AppHosts/Network can only show from inside the deployed app.</summary>
internal static class NetworkChecks
{
    public static async Task RunAsync(IConfiguration configuration, CancellationToken cancellationToken)
    {
        // Both endpoints of the account resolve to private addresses, so the round trips went through them.
        foreach (var name in (string[])["blobs", "queues"])
        {
            var host = new Uri(configuration.GetConnectionString(name)!).Host;
            var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cancellationToken);
            if (addresses.Length == 0 || !addresses.All(a => a.GetAddressBytes()[0] == 10))
            {
                throw new InvalidOperationException($"{name} resolves to {string.Join(", ", addresses.AsEnumerable())}, not a private address.");
            }
        }

        // The subnet's rule denies port 80 to the internet, and 443 stays open.
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        await client.GetStringAsync("https://api.ipify.org", cancellationToken);
        try
        {
            // Any answer, an error status too, means the request got out.
            using var response = await client.GetAsync("http://api.ipify.org", cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return;
        }

        throw new InvalidOperationException("Port 80 went out, although the network security group denies it.");
    }

    public static async Task<string> EgressAddressAsync(CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        return await client.GetStringAsync("https://api.ipify.org", cancellationToken);
    }
}
