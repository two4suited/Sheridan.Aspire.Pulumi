using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Producer;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Microsoft.Azure.Cosmos;

namespace TestApi;

/// <summary>
/// <c>POST /flood?source=servicebus|topic|eventhub|cosmos|blob&amp;count=N</c> sends to one event source of the Functions
/// test app, whose triggers take their time over content that starts with "flood".
/// </summary>
internal static class Flood
{
    public static void Register(WebApplicationBuilder builder)
    {
        builder.AddAzureBlobServiceClient("blobs");
        builder.AddAzureServiceBusClient("messaging");
        builder.AddAzureCosmosClient("cosmos");
        // A hub is only there when deployed.
        if (builder.Configuration.GetConnectionString("telemetry") is not null)
        {
            builder.AddAzureEventHubProducerClient("telemetry");
        }
    }

    public static void Map(WebApplication app) => app.MapPost("/flood", async (string source, int count, IServiceProvider services, CancellationToken cancellationToken) =>
    {
        count = Math.Clamp(count, 1, 20000);
        var run = Guid.NewGuid().ToString("N");
        var ids = Enumerable.Range(0, count).Select(i => $"flood-{run}-{i}").ToArray();
        foreach (var batch in ids.Chunk(100))
        {
            switch (source)
            {
                case "servicebus" or "topic":
                    await using (var sender = services.GetRequiredService<ServiceBusClient>().CreateSender(source == "topic" ? "events" : "orders"))
                    {
                        await sender.SendMessagesAsync(batch.Select(id => new ServiceBusMessage(id) { Subject = "keep" }), cancellationToken);
                    }

                    break;
                case "eventhub":
                    await services.GetRequiredService<EventHubProducerClient>().SendAsync(batch.Select(id => new EventData(id)), cancellationToken);
                    break;
                case "cosmos":
                    var container = services.GetRequiredService<CosmosClient>().GetContainer("db", "items");
                    await Task.WhenAll(batch.Select(id => container.CreateItemAsync(new { id }, new PartitionKey(id), cancellationToken: cancellationToken)));
                    break;
                case "blob":
                    var blobs = services.GetRequiredService<BlobServiceClient>().GetBlobContainerClient("e2e-in");
                    await blobs.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
                    await Task.WhenAll(batch.Select(id => blobs.UploadBlobAsync(id, BinaryData.FromString(id), cancellationToken)));
                    break;
                default:
                    return Results.BadRequest($"Unknown source '{source}'.");
            }
        }

        return Results.Ok(new { sent = count, source });
    });
}
