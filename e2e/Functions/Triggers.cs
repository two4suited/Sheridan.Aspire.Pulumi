using System.Collections.Concurrent;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Producer;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TestApi;

namespace Functions;

/// <summary>
/// One function per trigger. Each records what it received; <c>/verify</c> starts them all and waits. The record
/// is in memory, so the app has to run as one instance.
/// </summary>
public sealed class Triggers(
    BlobServiceClient blobs, QueueServiceClient queues, ServiceBusClient serviceBus, CosmosClient cosmos, NpgsqlDataSource postgres,
    IServiceProvider services, IConfiguration configuration)
{
    private static readonly ConcurrentDictionary<string, bool> Received = new();

    [Function("BlobArrived")]
    public async Task BlobArrived([BlobTrigger("e2e-in/{name}", Connection = "blobs")] string content)
    {
        if (!await FloodAsync(content, TimeSpan.FromSeconds(2)))
        {
            Record("blob", content);
        }
    }

    // Its return value is an output binding, so the message on e2e-out proves that too.
    [Function("QueueArrived")]
    [QueueOutput("e2e-out", Connection = "queues")]
    public async Task<string?> QueueArrived([QueueTrigger("e2e-queue", Connection = "queues")] string message)
    {
        // A message of /flood takes a while, so that the queue backs up and the app scales.
        if (await FloodAsync(message, TimeSpan.FromSeconds(2)))
        {
            return null; // nothing for the output queue, which /verify reads
        }

        Record("queue", message);
        return message;
    }

    // Puts work on the queue, to watch the app scale out: /flood?count=2000
    [Function("flood")]
    public async Task<IActionResult> Flood(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post")] HttpRequest request, CancellationToken cancellationToken)
    {
        var count = int.TryParse(request.Query["count"], out var asked) ? Math.Clamp(asked, 1, 5000) : 1000;
        var queue = queues.GetQueueClient("e2e-queue");
        await queue.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        var message = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("flood"));
        for (var sent = 0; sent < count; sent += 100)
        {
            await Task.WhenAll(Enumerable.Range(0, Math.Min(100, count - sent)).Select(_ => queue.SendMessageAsync(message, cancellationToken)));
        }

        return new OkObjectResult(new { sent = count });
    }

    [Function("ServiceBusQueueArrived")]
    public async Task ServiceBusQueueArrived([ServiceBusTrigger("orders", Connection = "messaging")] string message)
    {
        if (!await FloodAsync(message, TimeSpan.FromSeconds(2)))
        {
            Record("servicebus-queue", message);
        }
    }

    [Function("ServiceBusTopicArrived")]
    public async Task ServiceBusTopicArrived([ServiceBusTrigger("events", "audit", Connection = "messaging")] string message)
    {
        if (!await FloodAsync(message, TimeSpan.FromSeconds(2)))
        {
            Record("servicebus-topic", message);
        }
    }

    [Function("CosmosChanged")]
    public async Task CosmosChanged(
        [CosmosDBTrigger("db", "items", Connection = "cosmos", LeaseContainerName = "leases", StartFromBeginning = true)] IReadOnlyList<Item> items)
    {
        foreach (var item in items)
        {
            if (await FloodAsync(item.id, TimeSpan.FromMilliseconds(100)))
            {
                continue;
            }

            Record("cosmos", item.id);
        }
    }

    // Disabled when there is no hub, which is when running locally.
    [Function("EventHubArrived")]
    public async Task EventHubArrived([EventHubTrigger("telemetry", Connection = "eventhubs")] string[] messages)
    {
        foreach (var message in messages)
        {
            if (await FloodAsync(message, TimeSpan.FromMilliseconds(100)))
            {
                continue;
            }

            Record("eventhub", message);
        }
    }

    [Function("verify")]
    public async Task<IActionResult> Verify(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get")] HttpRequest request, CancellationToken cancellationToken)
    {
        // Calls take turns, because each one empties the output queue.
        if (!await Gate.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken))
        {
            return new ObjectResult(new { passed = false, errors = new { verify = "Another call is running. Try again when it ends." } }) { StatusCode = 503 };
        }

        try
        {
            return await RunAsync(cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private async Task<IActionResult> RunAsync(CancellationToken requestAborted)
    {
        // One deadline for everything, inside the 240 seconds the ingress allows, so a failure is still reported.
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        overall.CancelAfter(TimeSpan.FromSeconds(210));
        var cancellationToken = overall.Token;
        var id = $"e2e{Guid.NewGuid():N}";
        var starts = new Dictionary<string, Func<Task>>
        {
            ["blob"] = async () =>
            {
                var container = blobs.GetBlobContainerClient("e2e-in");
                await container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
                await container.UploadBlobAsync(id, BinaryData.FromString(id), cancellationToken);
            },
            ["queue"] = async () =>
            {
                // The trigger reads Base64, which is not what the client sends by default.
                var queue = queues.GetQueueClient("e2e-queue");
                await queue.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
                await queue.SendMessageAsync(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(id)), cancellationToken);
            },
            ["servicebus-queue"] = async () =>
            {
                await using var sender = serviceBus.CreateSender("orders");
                await sender.SendMessageAsync(new ServiceBusMessage(id), cancellationToken);
            },
            ["servicebus-topic"] = async () =>
            {
                await using var sender = serviceBus.CreateSender("events");
                await sender.SendMessageAsync(new ServiceBusMessage(id) { Subject = "keep" }, cancellationToken);
            },
            ["cosmos"] = () => cosmos.GetContainer("db", "items")
                .CreateItemAsync(new Item(id), new PartitionKey(id), cancellationToken: cancellationToken),
        };

        if (services.GetService<EventHubProducerClient>() is { } hub)
        {
            starts["eventhub"] = () => hub.SendAsync([new EventData(id)], cancellationToken);
        }

        var errors = new Dictionary<string, string>();

        // Not triggers: the function app reads and writes its databases itself, with its own identity.
        var databases = new Dictionary<string, Func<CancellationToken, Task>>
        {
            ["postgres"] = token => DatabaseChecks.PostgresAsync(postgres, token),
        };
        if (services.GetService<SqlConnection>() is { } sql)
        {
            databases["sql"] = token => DatabaseChecks.SqlAsync(sql, token);
        }

        var tried = starts.Keys.Concat(databases.Keys).ToHashSet();
        foreach (var missing in (configuration["E2E:Checks"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Where(name => !tried.Contains(name)))
        {
            errors[missing] = "Not tried: the app has no settings for it.";
        }

        foreach (var (name, check) in databases)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                await check(timeout.Token);
            }
            catch (Exception ex)
            {
                errors[name] = $"{ex.GetType().Name}: {ex.Message.Split('\n')[0].Trim()}";
            }
        }

        foreach (var (name, start) in starts)
        {
            try
            {
                await start();
            }
            catch (Exception ex)
            {
                errors[name] = $"{ex.GetType().Name}: {ex.Message.Split('\n')[0].Trim()}";
            }
        }

        // The blob trigger polls, and can take a minute or two to see a new blob.
        var deadline = DateTime.UtcNow.AddSeconds(120);
        var expected = starts.Keys.Where(name => !errors.ContainsKey(name)).ToList();
        try
        {
            while (expected.Any(name => !Received.ContainsKey($"{name}:{id}")) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
        }
        catch (OperationCanceledException) when (!requestAborted.IsCancellationRequested)
        {
            // Out of time: report what arrived.
        }

        foreach (var name in expected.Where(name => !Received.ContainsKey($"{name}:{id}")))
        {
            errors[name] = "The trigger did not fire.";
        }

        try
        {
            if (!errors.ContainsKey("queue") && !await ReadOutputAsync(id, cancellationToken))
            {
                errors["queue-output"] = "The output binding's message did not arrive.";
            }
        }
        catch (OperationCanceledException) when (!requestAborted.IsCancellationRequested)
        {
            errors["queue-output"] = "There was no time left to read the output binding's message.";
        }

        var passed = errors.Count == 0;
        var revision = Environment.GetEnvironmentVariable("CONTAINER_APP_REVISION");
        return new ObjectResult(new { passed, revision, errors }) { StatusCode = passed ? 200 : 500 };
    }

    private async Task<bool> ReadOutputAsync(string id, CancellationToken cancellationToken)
    {
        var queue = queues.GetQueueClient("e2e-out");
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (await queue.ExistsAsync(cancellationToken))
            {
                var messages = await queue.ReceiveMessagesAsync(32, cancellationToken: cancellationToken);
                foreach (var message in messages.Value)
                {
                    await queue.DeleteMessageAsync(message.MessageId, message.PopReceipt, cancellationToken);
                    if (System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(message.MessageText)) == id)
                    {
                        return true;
                    }
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }

        return false;
    }

    // What is sent to make the app scale takes a while, so that it backs up, and is not recorded.
    private static async Task<bool> FloodAsync(string content, TimeSpan delay)
    {
        if (!content.StartsWith("flood", StringComparison.Ordinal))
        {
            return false;
        }

        await Task.Delay(delay);
        return true;
    }

    private static void Record(string source, string id) => Received[$"{source}:{id}"] = true;
}

// Lower case because that is the property Cosmos DB reads.
public sealed record Item(string id);
