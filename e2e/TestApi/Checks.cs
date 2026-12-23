using Azure;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;

namespace TestApi;

internal sealed record CheckResult(string Name, bool Passed, string? Error);

/// <summary>
/// The round trips, by connection name: each writes something, reads it back and deletes it, with the Aspire
/// client integration an app would use.
/// </summary>
internal static class Checks
{
    public static void Register(WebApplicationBuilder builder, string name)
    {
        switch (name)
        {
            case "blobs":
                builder.AddKeyedAzureBlobServiceClient(name);
                break;
            case "queues":
                builder.AddKeyedAzureQueueServiceClient(name);
                break;
            case "tables":
                builder.AddKeyedAzureTableServiceClient(name);
                break;
            default:
                throw new InvalidOperationException($"E2E:Checks names '{name}', which has no check.");
        }
    }

    public static async Task<CheckResult> RunAsync(IServiceProvider services, string name, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            await (name switch
            {
                "blobs" => BlobsAsync(services.GetRequiredKeyedService<BlobServiceClient>(name), timeout.Token),
                "queues" => QueuesAsync(services.GetRequiredKeyedService<QueueServiceClient>(name), timeout.Token),
                "tables" => TablesAsync(services.GetRequiredKeyedService<TableServiceClient>(name), timeout.Token),
                _ => throw new InvalidOperationException($"No check for '{name}'."),
            });
            return new(name, true, null);
        }
        catch (Exception ex)
        {
            // Enough to file a bug from, without dumping request headers on a public endpoint.
            var status = ex is RequestFailedException failed ? $" {failed.Status} {failed.ErrorCode}" : "";
            return new(name, false, $"{ex.GetType().Name}{status}: {ex.Message.Split('\n')[0].Trim()}");
        }
    }

    private static async Task BlobsAsync(BlobServiceClient client, CancellationToken cancellationToken)
    {
        var id = NewId();
        var container = client.GetBlobContainerClient(id);
        await container.CreateAsync(cancellationToken: cancellationToken);
        await ThenDeleteAsync(
            async () =>
            {
                var blob = container.GetBlobClient("round-trip");
                await blob.UploadAsync(BinaryData.FromString(id), cancellationToken);
                var content = await blob.DownloadContentAsync(cancellationToken);
                Expect(id, content.Value.Content.ToString());
            },
            token => container.DeleteAsync(cancellationToken: token));
    }

    private static async Task QueuesAsync(QueueServiceClient client, CancellationToken cancellationToken)
    {
        var id = NewId();
        var queue = client.GetQueueClient(id);
        await queue.CreateAsync(cancellationToken: cancellationToken);
        await ThenDeleteAsync(
            async () =>
            {
                await queue.SendMessageAsync(id, cancellationToken);
                var message = await queue.ReceiveMessageAsync(cancellationToken: cancellationToken);
                Expect(id, message.Value?.MessageText);
            },
            token => queue.DeleteAsync(token));
    }

    private static async Task TablesAsync(TableServiceClient client, CancellationToken cancellationToken)
    {
        var id = NewId();
        var table = client.GetTableClient(id);
        await table.CreateAsync(cancellationToken);
        await ThenDeleteAsync(
            async () =>
            {
                await table.AddEntityAsync(new TableEntity("e2e", "round-trip") { ["Value"] = id }, cancellationToken);
                var entity = await table.GetEntityAsync<TableEntity>("e2e", "round-trip", cancellationToken: cancellationToken);
                Expect(id, entity.Value.GetString("Value"));
            },
            token => table.DeleteAsync(token));
    }

    // Deletes with a token of its own, so that a timed out check still cleans up, and never lets a failed
    // delete replace the fault of the round trip.
    private static async Task ThenDeleteAsync(Func<Task> roundTrip, Func<CancellationToken, Task> delete)
    {
        var passed = false;
        try
        {
            await roundTrip();
            passed = true;
        }
        finally
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await delete(timeout.Token);
            }
            catch (Exception) when (!passed)
            {
            }
        }
    }

    // Valid as a container, queue and table name.
    private static string NewId() => $"e2e{Guid.NewGuid():N}";

    private static void Expect(string expected, string? actual)
    {
        if (actual != expected)
        {
            throw new InvalidOperationException($"Read back '{actual}' instead of '{expected}'.");
        }
    }
}
