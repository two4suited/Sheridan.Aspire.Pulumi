using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;

namespace TestApi;

/// <summary>
/// The worker and the job: each takes messages from its queue and writes a blob named after every message.
/// The <c>work</c> check sends one to each, and waits for the worker's blob.
/// </summary>
internal static class Work
{
    private const string Container = "work";

    public static void Register(WebApplicationBuilder builder, string role)
    {
        Checks.Register(builder, "messaging");
        Checks.Register(builder, "blobs");
        if (role == "worker")
        {
            builder.Services.AddHostedService<Worker>();
        }
    }

    public static async Task RoundTripAsync(ServiceBusClient messaging, BlobServiceClient storage, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        foreach (var queue in new[] { "work", "jobs" })
        {
            await using var sender = messaging.CreateSender(queue);
            await sender.SendMessageAsync(new ServiceBusMessage(id), cancellationToken);
        }

        var blob = storage.GetBlobContainerClient(Container).GetBlobClient($"work-{id}");
        while (!await BlobExistsAsync(blob, cancellationToken))
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }

        await blob.DeleteIfExistsAsync(cancellationToken: cancellationToken);
    }

    /// <summary>Drains the <c>jobs</c> queue. Fails when there was nothing to take, so that an execution's status tells.</summary>
    public static async Task<int> RunJobAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var storage = services.GetRequiredKeyedService<BlobServiceClient>("blobs");
        await using var receiver = services.GetRequiredKeyedService<ServiceBusClient>("messaging").CreateReceiver("jobs");
        var handled = 0;
        while (await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(30), cancellationToken) is { } message)
        {
            await WriteAsync(storage, $"job-{message.Body}", cancellationToken);
            await receiver.CompleteMessageAsync(message, cancellationToken);
            handled++;
        }

        Console.WriteLine($"Job handled {handled} messages.");
        return handled > 0 ? 0 : 1;
    }

    private static async Task<bool> BlobExistsAsync(BlobClient blob, CancellationToken cancellationToken) =>
        (await blob.ExistsAsync(cancellationToken)).Value;

    private static async Task WriteAsync(BlobServiceClient storage, string name, CancellationToken cancellationToken)
    {
        var container = storage.GetBlobContainerClient(Container);
        await container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        await container.GetBlobClient(name).UploadAsync(BinaryData.FromString("handled"), overwrite: true, cancellationToken);
    }

    private sealed class Worker(IServiceProvider services, ILogger<Worker> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var storage = services.GetRequiredKeyedService<BlobServiceClient>("blobs");
            await using var processor = services.GetRequiredKeyedService<ServiceBusClient>("messaging").CreateProcessor("work");
            processor.ProcessMessageAsync += args => WriteAsync(storage, $"work-{args.Message.Body}", args.CancellationToken);
            processor.ProcessErrorAsync += args =>
            {
                logger.LogError(args.Exception, "Receiving from the queue failed.");
                return Task.CompletedTask;
            };
            await processor.StartProcessingAsync(stoppingToken);
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
    }
}
