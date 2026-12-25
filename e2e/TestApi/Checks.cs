using System.Net.WebSockets;
using System.Text;
using Azure;
using Azure.Containers.ContainerRegistry;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Data.AppConfiguration;
using Azure.Data.Tables;
using Azure.Identity;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Consumer;
using Azure.Messaging.EventHubs.Producer;
using Azure.Messaging.WebPubSub;
using Azure.Messaging.ServiceBus;
using Azure.Security.KeyVault.Secrets;
using Azure.Storage.Blobs;
using Azure.Storage.Files.DataLake;
using Azure.Storage.Queues;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.SignalR;
using Microsoft.Azure.SignalR.Management;
using Microsoft.Data.SqlClient;
using Npgsql;
using StackExchange.Redis;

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
        ReadFromKeyVault(builder, name);
        var connection = builder.Configuration.GetConnectionString(name);
        switch (KindOf(name))
        {
            case "blobs" or "learnblobs":
                builder.AddKeyedAzureBlobServiceClient(name);
                break;
            case "queues":
                builder.AddKeyedAzureQueueServiceClient(name);
                break;
            case "tables":
                builder.AddKeyedAzureTableServiceClient(name);
                break;
            case "items":
                builder.AddKeyedAzureCosmosContainer(name);
                break;
            case "appdb":
                builder.AddKeyedAzureNpgsqlDataSource(name);
                break;
            case "cache" or "managed":
                // With access keys the password is in the connection string, and there is nothing to sign in to.
                if (connection?.Contains("password=", StringComparison.OrdinalIgnoreCase) == true)
                {
                    builder.AddKeyedRedisClient(name);
                }
                else
                {
                    builder.AddKeyedRedisClientBuilder(name).WithAzureAuthentication();
                }

                break;
            case "lake":
                builder.Services.AddKeyedSingleton(name, (_, _) => FileSystemFor(connection!));
                break;
            case "acr":
                builder.Services.AddKeyedSingleton(name, (_, _) => new ContainerRegistryContentClient(
                    new Uri($"https://{builder.Configuration["E2E:Registry"]}"), "e2e-check", new DefaultAzureCredential()));
                break;
            case "messaging":
                builder.AddKeyedAzureServiceBusClient(name);
                break;
            case "vault":
                builder.Services.AddKeyedSingleton(name, (_, _) => new SecretClient(new Uri(builder.Configuration.GetConnectionString(name)!), new DefaultAzureCredential()));
                break;
            case "network":
            case "insights" or "identity" or "federation" or "secret" or "secretrefs" or "appregistration":
                break;
            case "vaultx" or "seeded":
                builder.Services.AddKeyedSingleton(name, (_, _) => new SecretClient(new Uri(builder.Configuration.GetConnectionString(name)!), new DefaultAzureCredential()));
                break;
            case "configx" or "configro":
                builder.Services.AddKeyedSingleton(name, (_, _) => ConfigurationClientFor(builder.Configuration.GetConnectionString(name)!));
                break;
            // No clients: see PrivateChecks.
            case "private" or "registry":
                break;
            case "sqldb":
                builder.AddKeyedSqlServerClient(name);
                break;
            case "telemetry":
                builder.AddKeyedAzureEventHubProducerClient(name);
                builder.AddKeyedAzureEventHubConsumerClient(name, settings => settings.ConsumerGroup = EventHubConsumerClient.DefaultConsumerGroupName);
                break;
            case "signalr":
                builder.Services.AddKeyedSingleton(name, (_, _) => SignalRManagerFor(builder.Configuration.GetConnectionString(name)!));
                break;
            case "processor":
                // The connection string names the hub and the consumer group, so nothing is set here.
                builder.AddKeyedAzureEventHubProducerClient(name);
                builder.AddKeyedAzureEventHubConsumerClient(name);
                break;
            case "chat":
                builder.Services.AddSignalR().AddAzureSignalR(builder.Configuration.GetConnectionString(name)!);
                break;
            case "webhooks":
                break;
            case "webpubsub":
                builder.AddKeyedAzureWebPubSubServiceClient(name, settings => settings.HubName = "e2e");
                break;
            // A round trip through the worker, with the "messaging" and "blobs" clients. See Work.
            case "work":
                break;
            case "appconfig":
                builder.Services.AddKeyedSingleton(name, (_, _) => ConfigurationClientFor(builder.Configuration.GetConnectionString(name)!));
                break;
            default:
                AiChecks.Register(builder, name);
                break;
        }
    }

    public static async Task<CheckResult> RunAsync(IServiceProvider services, string name, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            await (KindOf(name) switch
            {
                "lake" => DataLakeAsync(services.GetRequiredKeyedService<DataLakeFileSystemClient>(name), timeout.Token),
                "acr" => RegistryAsync(services.GetRequiredKeyedService<ContainerRegistryContentClient>(name), timeout.Token),
                "blobs" or "learnblobs" => BlobsAsync(services.GetRequiredKeyedService<BlobServiceClient>(name), timeout.Token),
                "network" => NetworkChecks.RunAsync(services.GetRequiredService<IConfiguration>(), timeout.Token),
                "queues" => QueuesAsync(services.GetRequiredKeyedService<QueueServiceClient>(name), timeout.Token),
                "tables" => TablesAsync(services.GetRequiredKeyedService<TableServiceClient>(name), timeout.Token),
                "items" => CosmosAsync(services.GetRequiredKeyedService<Container>(name), timeout.Token),
                "appdb" => DatabaseChecks.PostgresAsync(services.GetRequiredKeyedService<NpgsqlDataSource>(name), timeout.Token),
                "cache" or "managed" => RedisAsync(services.GetRequiredKeyedService<IConnectionMultiplexer>(name)),
                "messaging" => OneAtATimeAsync(() => ServiceBusAsync(services.GetRequiredKeyedService<ServiceBusClient>(name), timeout.Token), timeout.Token),
                "work" => Work.RoundTripAsync(services.GetRequiredKeyedService<ServiceBusClient>("messaging"), services.GetRequiredKeyedService<BlobServiceClient>("blobs"), timeout.Token),
                "private" => PrivateChecks.AddressesAsync(services.GetRequiredService<IConfiguration>(), timeout.Token),
                "registry" => PrivateChecks.RegistryAsync(services.GetRequiredService<IConfiguration>()["E2E:Registry"]!, timeout.Token),
                "appconfig" or "configx" => AppConfigurationAsync(services.GetRequiredKeyedService<ConfigurationClient>(name), timeout.Token),
                "vault" or "vaultx" => KeyVaultAsync(services.GetRequiredKeyedService<SecretClient>(name), timeout.Token),
                "configro" => AppConfigurationReadOnlyAsync(services.GetRequiredKeyedService<ConfigurationClient>(name), timeout.Token),
                "seeded" => SeededVaultAsync(services.GetRequiredKeyedService<SecretClient>(name), services.GetRequiredService<IConfiguration>(), timeout.Token),
                "secretrefs" => SecretReferencesAsync(services.GetRequiredService<IConfiguration>(), timeout.Token),
                // Only that the value arrived: comparing it with the parameter is left to whoever deployed it.
                "secret" => Task.Run(() => Expect("set", string.IsNullOrEmpty(services.GetRequiredService<IConfiguration>()["E2E:Secret"]) ? "empty" : "set")),
                // Only that the connection string arrived: what is sent is looked for by hand, after POST /telemetry.
                "insights" => Task.Run(() => Expect("InstrumentationKey=", services.GetRequiredService<IConfiguration>()["APPLICATIONINSIGHTS_CONNECTION_STRING"]?.Split(';')
                    .FirstOrDefault(part => part.StartsWith("InstrumentationKey=", StringComparison.Ordinal))?[..19])),
                "appregistration" => IdentityChecks.AppRegistrationAsync(services.GetRequiredService<IConfiguration>(), timeout.Token),
                "identity" => IdentityChecks.AppAsync(services.GetRequiredService<IConfiguration>(), timeout.Token),
                "federation" => IdentityChecks.FederationAsync(services.GetRequiredService<IConfiguration>(), timeout.Token),
                "sqldb" => DatabaseChecks.SqlAsync(services.GetRequiredKeyedService<SqlConnection>(name), timeout.Token),
                "telemetry" => EventHubsAsync(services.GetRequiredKeyedService<EventHubProducerClient>(name), services.GetRequiredKeyedService<EventHubConsumerClient>(name), timeout.Token),
                "signalr" => SignalRAsync(services.GetRequiredKeyedService<ServiceManager>(name), timeout.Token),
                "processor" => ConsumerGroupAsync(services, name, timeout.Token),
                "chat" => ChatWithRetriesAsync(services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>(), timeout.Token),
                "webhooks" => WebhooksAsync(services.GetRequiredService<IConfiguration>(), timeout.Token),
                "webpubsub" => WebPubSubAsync(services.GetRequiredKeyedService<WebPubSubServiceClient>(name), timeout.Token),
                _ => AiChecks.RunAsync(services, name, timeout.Token),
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

    // "managed-own" is checked as "managed": what follows the hyphen only tells two resources of a kind apart.
    private static string KindOf(string name) => name.Split('-')[0];

    // With access keys, a deployed Redis or Cosmos DB gives the URI of the secret that holds its connection string.
    private static void ReadFromKeyVault(WebApplicationBuilder builder, string name)
    {
        if (!Uri.TryCreate(builder.Configuration.GetConnectionString(name), UriKind.Absolute, out var uri)
            || !uri.Host.EndsWith(".vault.azure.net", StringComparison.OrdinalIgnoreCase)
            || !uri.AbsolutePath.StartsWith("/secrets/", StringComparison.Ordinal))
        {
            return;
        }

        var vault = new SecretClient(new Uri(uri.GetLeftPart(UriPartial.Authority)), new DefaultAzureCredential());
        builder.Configuration[$"ConnectionStrings:{name}"] = vault.GetSecret(uri.Segments[2].TrimEnd('/')).Value.Value;
    }

    private static DataLakeFileSystemClient FileSystemFor(string connection)
    {
        var parts = connection.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Split('=', 2))
            .ToDictionary(part => part[0], part => part[1], StringComparer.OrdinalIgnoreCase);
        return new DataLakeServiceClient(new Uri(parts["Endpoint"]), new DefaultAzureCredential()).GetFileSystemClient(parts["FileSystemName"]);
    }

    /// <summary>Writes a file in a directory of its own, which only a hierarchical namespace has.</summary>
    private static async Task DataLakeAsync(DataLakeFileSystemClient fileSystem, CancellationToken cancellationToken)
    {
        var id = NewId();
        var directory = fileSystem.GetDirectoryClient(id);
        await directory.CreateAsync(cancellationToken: cancellationToken);
        await Cleanup.ThenDeleteAsync(
            async () =>
            {
                var file = directory.GetFileClient("round-trip");
                await file.UploadAsync(BinaryData.FromString(id).ToStream(), overwrite: true, cancellationToken);
                var content = await file.ReadContentAsync(cancellationToken);
                Expect(id, content.Value.Content.ToString());
            },
            token => directory.DeleteAsync(cancellationToken: token));
    }

    /// <summary>Pushes a manifest and reads it back. It stays: deleting takes a role the app doesn't have.</summary>
    private static async Task RegistryAsync(ContainerRegistryContentClient client, CancellationToken cancellationToken)
    {
        var id = NewId();
        var blob = await client.UploadBlobAsync(BinaryData.FromString("{}"), cancellationToken);
        var config = new OciDescriptor { MediaType = "application/vnd.oci.image.config.v1+json", Digest = blob.Value.Digest, SizeInBytes = 2 };
        var manifest = new OciImageManifest(2) { Configuration = config };
        manifest.Layers.Add(new OciDescriptor { MediaType = config.MediaType, Digest = blob.Value.Digest, SizeInBytes = 2 });
        var pushed = await client.SetManifestAsync(manifest, id, cancellationToken: cancellationToken);
        var read = await client.GetManifestAsync(id, cancellationToken);
        Expect(pushed.Value.Digest, read.Value.Digest);
    }

    private static async Task BlobsAsync(BlobServiceClient client, CancellationToken cancellationToken)
    {
        var id = NewId();
        var container = client.GetBlobContainerClient(id);
        await container.CreateAsync(cancellationToken: cancellationToken);
        await Cleanup.ThenDeleteAsync(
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
        await Cleanup.ThenDeleteAsync(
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
        await Cleanup.ThenDeleteAsync(
            async () =>
            {
                await table.AddEntityAsync(new TableEntity("e2e", "round-trip") { ["Value"] = id }, cancellationToken);
                var entity = await table.GetEntityAsync<TableEntity>("e2e", "round-trip", cancellationToken: cancellationToken);
                Expect(id, entity.Value.GetString("Value"));
            },
            token => table.DeleteAsync(token));
    }

    private static async Task CosmosAsync(Container container, CancellationToken cancellationToken)
    {
        // Partitioned by /id, as the AppHost declares it.
        var id = NewId();
        var key = new PartitionKey(id);
        await container.CreateItemAsync(new { id }, key, cancellationToken: cancellationToken);
        await Cleanup.ThenDeleteAsync(
            async () =>
            {
                var item = await container.ReadItemAsync<Dictionary<string, object>>(id, key, cancellationToken: cancellationToken);
                Expect(id, item.Resource["id"].ToString());
            },
            token => container.DeleteItemAsync<Dictionary<string, object>>(id, key, cancellationToken: token));
    }

    /// <summary>Sends to one partition and reads from where that partition ended before. Events expire on their own.</summary>
    private static async Task EventHubsAsync(EventHubProducerClient producer, EventHubConsumerClient consumer, CancellationToken cancellationToken)
    {
        var id = NewId();
        var partition = (await producer.GetPartitionIdsAsync(cancellationToken))[0];
        var last = (await producer.GetPartitionPropertiesAsync(partition, cancellationToken)).LastEnqueuedSequenceNumber;
        await producer.SendAsync([new EventData(id)], new SendEventOptions { PartitionId = partition }, cancellationToken);
        await foreach (var received in consumer.ReadEventsFromPartitionAsync(partition, EventPosition.FromSequenceNumber(last, isInclusive: false), cancellationToken))
        {
            if (received.Data.EventBody.ToString() == id)
            {
                return;
            }
        }

        throw new InvalidOperationException("The event did not arrive.");
    }

    private static Task ConsumerGroupAsync(IServiceProvider services, string name, CancellationToken cancellationToken)
    {
        var consumer = services.GetRequiredKeyedService<EventHubConsumerClient>(name);
        Expect(name, consumer.ConsumerGroup);
        return EventHubsAsync(services.GetRequiredKeyedService<EventHubProducerClient>(name), consumer, cancellationToken);
    }

    // A client in the same container as the hub fails about one time in five, with a disconnect or no answer, while one
    // outside passed 30 times of 30. So a few short attempts.
    private static async Task ChatWithRetriesAsync(Microsoft.AspNetCore.Hosting.Server.IServer server, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                await ChatAsync(server, timeout.Token);
                return;
            }
            catch (Exception) when (attempt < 3 && !cancellationToken.IsCancellationRequested)
            {
            }
        }
    }

    /// <summary>Default mode: a client connects to this app's hub, is sent on to the service, and calls the hub.</summary>
    private static async Task ChatAsync(Microsoft.AspNetCore.Hosting.Server.IServer server, CancellationToken cancellationToken)
    {
        var id = NewId();
        var address = new Uri(server.Features.Get<IServerAddressesFeature>()!.Addresses.First(a => a.StartsWith("http:", StringComparison.Ordinal))
            .Replace("[::]", "localhost").Replace("+", "localhost").Replace("*", "localhost").Replace("0.0.0.0", "localhost"));
        await using var client = new HubConnectionBuilder().WithUrl(new Uri(address, "/chat")).Build();
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.On<string>("e2e", message =>
        {
            if (message == id)
            {
                received.TrySetResult(message);
            }
        });
        await client.StartAsync(cancellationToken);
        await client.InvokeAsync("Broadcast", id, cancellationToken);
        Expect(id, await received.Task.WaitAsync(cancellationToken));
    }

    /// <summary>
    /// For each hub of E2E:WebhookHubs (hub=app): sends a user event and expects the answer of that app's event
    /// handler, which the service calls.
    /// </summary>
    private static async Task WebhooksAsync(IConfiguration configuration, CancellationToken cancellationToken)
    {
        var connection = configuration.GetConnectionString("webhooks")!;
        var endpoint = new Uri(connection.StartsWith("Endpoint=", StringComparison.OrdinalIgnoreCase)
            ? connection.Split(';')[0]["Endpoint=".Length..]
            : connection);
        foreach (var pair in configuration["E2E:WebhookHubs"]!.Split(','))
        {
            var (hub, app) = (pair.Split('=')[0], pair.Split('=')[1]);
            var id = NewId();
            var service = new WebPubSubServiceClient(endpoint, hub, new DefaultAzureCredential());
            using var client = new ClientWebSocket();
            await client.ConnectAsync(await service.GetClientAccessUriAsync(cancellationToken: cancellationToken), cancellationToken);
            await client.SendAsync(Encoding.UTF8.GetBytes(id), WebSocketMessageType.Text, true, cancellationToken);
            var buffer = new byte[512];
            var received = await client.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            Expect($"{app}:{id}", Encoding.UTF8.GetString(buffer, 0, received.Count));
        }
    }

    // The emulator gives a connection string with its key, a deployed service only its endpoint.
    private static ServiceManager SignalRManagerFor(string connection)
    {
        if (connection.Contains("AccessKey=", StringComparison.OrdinalIgnoreCase))
        {
            return new ServiceManagerBuilder()
                .WithOptions(options => options.ConnectionString = connection)
                .BuildServiceManager();
        }

        var endpoint = new Uri(connection.Split(';').Single(part => part.StartsWith("Endpoint=", StringComparison.OrdinalIgnoreCase))["Endpoint=".Length..]);
        return new ServiceManagerBuilder()
            .WithOptions(options => options.ServiceEndpoints = [new ServiceEndpoint(endpoint, new DefaultAzureCredential())])
            .BuildServiceManager();
    }

    /// <summary>Connects a client to the service and broadcasts to it through the management API.</summary>
    private static async Task SignalRAsync(ServiceManager manager, CancellationToken cancellationToken)
    {
        var id = NewId();
        await using var hub = await manager.CreateHubContextAsync("e2e", cancellationToken);
        var access = await hub.NegotiateAsync(cancellationToken: cancellationToken);
        await using var client = new HubConnectionBuilder()
            .WithUrl(access.Url!, options => options.AccessTokenProvider = () => Task.FromResult<string?>(access.AccessToken))
            .Build();
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.On<string>("e2e", message =>
        {
            if (message == id)
            {
                received.TrySetResult(message);
            }
        });
        await client.StartAsync(cancellationToken);
        await hub.Clients.All.SendCoreAsync("e2e", [id], cancellationToken);
        Expect(id, await received.Task.WaitAsync(cancellationToken));
    }

    private static async Task WebPubSubAsync(WebPubSubServiceClient service, CancellationToken cancellationToken)
    {
        var id = NewId();
        using var client = new ClientWebSocket();
        await client.ConnectAsync(await service.GetClientAccessUriAsync(cancellationToken: cancellationToken), cancellationToken);
        await service.SendToAllAsync(id, ContentType.TextPlain);
        // Every client of the hub gets every broadcast, so skip what other calls sent.
        var buffer = new byte[256];
        string message;
        do
        {
            var received = await client.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (received.MessageType == WebSocketMessageType.Close)
            {
                throw new InvalidOperationException("The service closed the connection before the message arrived.");
            }

            message = Encoding.UTF8.GetString(buffer, 0, received.Count);
        }
        while (message != id);
    }

    private static async Task RedisAsync(IConnectionMultiplexer connection)
    {
        var id = NewId();
        var database = connection.GetDatabase();
        await database.StringSetAsync(id, id, TimeSpan.FromMinutes(5));
        await Cleanup.ThenDeleteAsync(
            async () => Expect(id, await database.StringGetAsync(id)),
            _ => database.KeyDeleteAsync(id));
    }

    // The queue and subscription are shared, so two calls at once would take each other's messages.
    private static readonly SemaphoreSlim ServiceBusGate = new(1, 1);

    private static async Task OneAtATimeAsync(Func<Task> check, CancellationToken cancellationToken)
    {
        await ServiceBusGate.WaitAsync(cancellationToken);
        try
        {
            await check();
        }
        finally
        {
            ServiceBusGate.Release();
        }
    }

    /// <summary>Sends to the queue and to the topic, whose subscription only takes the subject "keep".</summary>
    private static async Task ServiceBusAsync(ServiceBusClient client, CancellationToken cancellationToken)
    {
        var id = NewId();

        await using (var sender = client.CreateSender("orders"))
        {
            await sender.SendMessageAsync(new ServiceBusMessage(id), cancellationToken);
        }

        await using (var receiver = client.CreateReceiver("orders"))
        {
            await ReceiveAsync(receiver, id, cancellationToken);
        }

        await using (var sender = client.CreateSender("events"))
        {
            // The first must be filtered out by the rule, so it is sent first.
            await sender.SendMessageAsync(new ServiceBusMessage($"{id}-dropped") { Subject = "drop" }, cancellationToken);
            await sender.SendMessageAsync(new ServiceBusMessage(id) { Subject = "keep" }, cancellationToken);
        }

        await using (var receiver = client.CreateReceiver("events", "audit"))
        {
            var seen = await ReceiveAsync(receiver, id, cancellationToken);
            // Order isn't guaranteed, so look once more for a message the rule should have dropped.
            var late = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(3), cancellationToken);
            if (late is not null)
            {
                await receiver.CompleteMessageAsync(late, cancellationToken);
                seen.Add(late.Body.ToString());
            }

            if (seen.Contains($"{id}-dropped"))
            {
                throw new InvalidOperationException("The subscription's rule let a message through.");
            }
        }
    }

    // Completes messages until the expected one, so that leftovers of an earlier failed check don't stay in front.
    private static async Task<List<string>> ReceiveAsync(ServiceBusReceiver receiver, string expected, CancellationToken cancellationToken)
    {
        var seen = new List<string>();
        while (!seen.Contains(expected))
        {
            var message = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(20), cancellationToken)
                ?? throw new InvalidOperationException($"The message did not arrive on {receiver.EntityPath}.");
            await receiver.CompleteMessageAsync(message, cancellationToken);
            seen.Add(message.Body.ToString());
        }

        return seen;
    }

    // The emulator gives a connection string with a key, a deployed store gives its endpoint. The client is made
    // here because the Aspire App Configuration integration only reads, and a round trip has to write.
    private static ConfigurationClient ConfigurationClientFor(string connection)
    {
        if (connection.Contains("Secret=", StringComparison.OrdinalIgnoreCase))
        {
            // The emulator's anonymous access rejects a signed request, so drop the signature, as the Aspire
            // configuration client does for "Anonymous=True".
            var options = new ConfigurationClientOptions();
            if (connection.Contains("Anonymous=True", StringComparison.OrdinalIgnoreCase))
            {
                options.AddPolicy(new RemoveAuthorization(), HttpPipelinePosition.PerRetry);
                connection = connection.Replace(";Anonymous=True", "", StringComparison.OrdinalIgnoreCase);
            }

            return new ConfigurationClient(connection, options);
        }

        var endpoint = connection.StartsWith("Endpoint=", StringComparison.OrdinalIgnoreCase)
            ? connection["Endpoint=".Length..].TrimEnd(';')
            : connection;
        return new ConfigurationClient(new Uri(endpoint), new DefaultAzureCredential());
    }

    private static async Task AppConfigurationAsync(ConfigurationClient client, CancellationToken cancellationToken)
    {
        var id = NewId();
        await client.SetConfigurationSettingAsync(id, id, cancellationToken: cancellationToken);
        await Cleanup.ThenDeleteAsync(
            async () =>
            {
                var setting = await client.GetConfigurationSettingAsync(id, cancellationToken: cancellationToken);
                Expect(id, setting.Value.Value);
            },
            token => client.DeleteConfigurationSettingAsync(id, cancellationToken: token));
    }

    // Only deployed: Key Vault has no emulator. The deleted secret stays soft-deleted, under a name not used again.
    private static async Task KeyVaultAsync(SecretClient client, CancellationToken cancellationToken)
    {
        var id = NewId();
        await client.SetSecretAsync(id, id, cancellationToken);
        await Cleanup.ThenDeleteAsync(
            async () => Expect(id, (await client.GetSecretAsync(id, cancellationToken: cancellationToken)).Value.Value),
            token => client.StartDeleteSecretAsync(id, token));
    }

    /// <summary>The secrets AddSecret wrote, read by an identity that may only read: writing one must be refused.</summary>
    private static async Task SeededVaultAsync(SecretClient client, IConfiguration configuration, CancellationToken cancellationToken)
    {
        var all = configuration.GetSection("E2E:Expected").GetChildren().ToList();
        Expect("2", all.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var expected in all)
        {
            // Not Expect: its message carries both values, and /verify is public.
            if ((await client.GetSecretAsync(expected.Key, cancellationToken: cancellationToken)).Value.Value != expected.Value)
            {
                throw new InvalidOperationException($"The secret '{expected.Key}' doesn't have the expected value.");
            }
        }

        await ExpectForbiddenAsync(() => client.SetSecretAsync(NewId(), "x", cancellationToken));
    }

    /// <summary>The secret URIs GetSecret put in the environment.</summary>
    private static async Task SecretReferencesAsync(IConfiguration configuration, CancellationToken cancellationToken)
    {
        var references = configuration.GetSection("E2E:SecretRefs").GetChildren().ToList();
        Expect("some", references.Count > 0 ? "some" : "none");
        foreach (var reference in references)
        {
            var id = new KeyVaultSecretIdentifier(new Uri(reference.Value!));
            var client = new SecretClient(id.VaultUri, new DefaultAzureCredential());
            var secret = await client.GetSecretAsync(id.Name, id.Version, cancellationToken: cancellationToken);
            Expect("set", string.IsNullOrEmpty(secret.Value.Value) ? "empty" : "set");
        }
    }

    private static async Task AppConfigurationReadOnlyAsync(ConfigurationClient client, CancellationToken cancellationToken)
    {
        await foreach (var _ in client.GetConfigurationSettingsAsync(new SettingSelector(), cancellationToken))
        {
            break;
        }

        await ExpectForbiddenAsync(() => client.SetConfigurationSettingAsync(NewId(), "x", cancellationToken: cancellationToken));
    }

    private static async Task ExpectForbiddenAsync(Func<Task> write)
    {
        try
        {
            await write();
        }
        catch (RequestFailedException ex) when (ex.Status == 403)
        {
            return;
        }

        throw new InvalidOperationException("A write that the role does not allow succeeded.");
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

internal sealed class ChatHub : Hub
{
    public Task Broadcast(string message) => Clients.All.SendAsync("e2e", message);
}

internal sealed class RemoveAuthorization : HttpPipelineSynchronousPolicy
{
    public override void OnSendingRequest(HttpMessage message) => message.Request.Headers.Remove("Authorization");
}
