using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace E2E.LocalRunTests;

/// <summary>Runs a test AppHost as <c>aspire run</c> does and calls <c>/verify</c> on its test API.</summary>
public class LocalRunTests
{
    [LocalRunFact]
    public Task Storage() => VerifyAsync(typeof(StorageAppHost));

    [LocalRunFact]
    public Task CosmosDB() => VerifyAsync(typeof(CosmosDBAppHost));

    [LocalRunFact]
    public Task CosmosDBPreviewEmulator() => VerifyAsync(typeof(CosmosDBAppHost), ["--E2E:Emulator=preview"], []);

    [LocalRunFact]
    public Task CosmosDBClassicEmulator() => VerifyAsync(typeof(CosmosDBAppHost), ["--E2E:Emulator=classic"], []);

    // Against an account in Azure instead of Azurite.
    [ExistingStorageFact]
    public Task StorageAsExisting() => VerifyAsync(typeof(StorageAppHost));

    // The testing builder gives every endpoint a random port unless told not to.
    private static readonly string[] FixedPorts = ["--E2E:Persist=true", "--DcpPublisher:RandomizePorts=false"];

    [LocalRunFact]
    public async Task StorageDataVolumeAndFixedPorts()
    {
        var name = $"e2e{Guid.NewGuid():N}";
        await WithAppAsync(typeof(StorageAppHost), FixedPorts, "storage", async (app, token) =>
        {
            var blobs = new BlobServiceClient(await app.GetConnectionStringAsync("blobs", token));
            Assert.Equal(11000, blobs.Uri.Port);
            Assert.True(await blobs.GetBlobContainerClient("declared-container").ExistsAsync(token), "The declared container is missing.");
            var queues = new QueueServiceClient(await app.GetConnectionStringAsync("queues", token));
            Assert.Equal(11001, queues.Uri.Port);
            Assert.True(await queues.GetQueueClient("declared-queue").ExistsAsync(token), "The declared queue is missing.");
            await blobs.CreateBlobContainerAsync(name, cancellationToken: token);
        });
        await WithAppAsync(typeof(StorageAppHost), FixedPorts, "storage", async (app, token) =>
        {
            var container = new BlobServiceClient(await app.GetConnectionStringAsync("blobs", token)).GetBlobContainerClient(name);
            Assert.True(await container.ExistsAsync(token), "The container did not survive a restart.");
            await container.DeleteAsync(cancellationToken: token);
        });
    }

    // Not the classic emulator: what it wrote to its volume was not there after a restart.
    [LocalRunFact]
    public async Task CosmosDBDataVolumeAndExplorer()
    {
        var id = $"e2e{Guid.NewGuid():N}";
        async Task WithContainerAsync(Func<DistributedApplication, Container, CancellationToken, Task> act) =>
            await WithAppAsync(typeof(CosmosDBAppHost), FixedPorts, "api", async (app, token) =>
            {
                var connection = (await app.GetConnectionStringAsync("cosmos", token))!;
                Assert.Contains(":11081", connection);
                using var client = new CosmosClient(
                    connection.Replace("DisableServerCertificateValidation=True;", "", StringComparison.Ordinal),
                    new CosmosClientOptions
                    {
                        ConnectionMode = ConnectionMode.Gateway,
                        LimitToEndpoint = true,
                        ServerCertificateCustomValidationCallback = (_, _, _) => true,
                    });
                await act(app, client.GetContainer("db", "items"), token);
            });

        await WithContainerAsync(async (_, container, token) =>
            await container.CreateItemAsync(new { id }, new PartitionKey(id), cancellationToken: token));
        await WithContainerAsync(async (_, container, token) =>
        {
            await container.ReadItemAsync<object>(id, new PartitionKey(id), cancellationToken: token);
            await container.DeleteItemAsync<object>(id, new PartitionKey(id), cancellationToken: token);
            using var http = new HttpClient();
            using var page = await http.GetAsync("http://localhost:11234/", token);
            Assert.True(page.IsSuccessStatusCode, $"Data Explorer answered {page.StatusCode}.");
        });
    }

    private static async Task WithAppAsync(
        Type appHost, string[] args, string resource, Func<DistributedApplication, CancellationToken, Task> act)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var builder = await DistributedApplicationTestingBuilder.CreateAsync(appHost, args, timeout.Token);
        await using var app = await builder.BuildAsync(timeout.Token);
        await app.StartAsync(timeout.Token);
        await app.Services.GetRequiredService<ResourceNotificationService>().WaitForResourceHealthyAsync(resource, timeout.Token);
        await act(app, timeout.Token);
        await app.StopAsync(timeout.Token);
    }

    [LocalRunFact]
    public Task PostgreSQL() => VerifyAsync(typeof(PostgreSQLAppHost));

    [LocalRunFact]
    public Task Redis() => VerifyAsync(typeof(RedisAppHost));

    [LocalRunFact]
    public Task ServiceBus() => VerifyAsync(typeof(ServiceBusAppHost));

    [LocalRunFact]
    public async Task ServiceBusWithACustomEmulator()
    {
        string[] args = ["--E2E:CustomEmulator=true"];
        // The check can't tell which SQL Server the emulator uses: only that it made none of its own.
        var model = await DistributedApplicationTestingBuilder.CreateAsync(typeof(ServiceBusAppHost), args);
        Assert.DoesNotContain(model.Resources, resource => resource.Name == "messaging-mssql");
        await VerifyAsync(typeof(ServiceBusAppHost), args, ["api"]);
    }

    [LocalRunFact]
    public Task SqlMessaging() => VerifyAsync(typeof(SqlMessagingAppHost));

    [LocalRunFact]
    public Task AppConfiguration() => VerifyAsync(typeof(AppConfigurationAppHost), "config-api");

    // Two runs on the fixed port, reading anonymously in the second what the first wrote to the data volume.
    [LocalRunFact]
    public async Task AppConfigurationWithEmulatorOptions()
    {
        var url = $"http://localhost:28483/kv/e2e{Guid.NewGuid():N}?api-version=2023-11-01";
        using var client = new HttpClient();
        for (var run = 1; run <= 2; run++)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            var builder = await DistributedApplicationTestingBuilder.CreateAsync(
                typeof(AppConfigurationAppHost), ["--E2E:EmulatorOptions=true"],
                // A fixed port is only kept when the testing host is told not to randomize ports.
                (options, _) => options.DisableDashboard = true, timeout.Token);
            builder.Configuration["DcpPublisher:RandomizePorts"] = "false";
            await using var app = await builder.BuildAsync(timeout.Token);
            await app.StartAsync(timeout.Token);
            await app.Services.GetRequiredService<ResourceNotificationService>().WaitForResourceHealthyAsync("config-api", timeout.Token);

            if (run == 1)
            {
                using var content = new StringContent("""{"value":"kept"}""", System.Text.Encoding.UTF8, "application/vnd.microsoft.appconfig.kv+json");
                using var written = await client.PutAsync(url, content, timeout.Token);
                written.EnsureSuccessStatusCode();
            }
            else
            {
                Assert.Contains("\"kept\"", await client.GetStringAsync(url, timeout.Token));
                using var deleted = await client.DeleteAsync(url, timeout.Token);
                deleted.EnsureSuccessStatusCode();
            }
        }
    }

    [LocalRunFact]
    public Task ContainerApps() => VerifyAsync(typeof(ContainerAppsAppHost), ["--Parameters:apitoken=local"], ["aca-web"]);

    // web calls the prebuilt container, which calls both projects back through service discovery.
    [LocalRunFact]
    public Task AksContainer() => WithAppAsync(typeof(AksContainerAppHost), [], "relay", async (app, token) =>
    {
        await app.Services.GetRequiredService<ResourceNotificationService>().WaitForResourceHealthyAsync("web", token);
        using var web = app.CreateHttpClient("web", "http");
        using var verified = await web.GetAsync("/verify", token);
        Assert.True(verified.IsSuccessStatusCode, await verified.Content.ReadAsStringAsync(token));
        using var relay = app.CreateHttpClient("relay", "http");
        Assert.Contains("\"from-relay\"", await relay.GetStringAsync("/", token));
        Assert.Contains("\"from-relay-env\"", await relay.GetStringAsync("/env", token));
        Assert.Contains("\"back-to-web\"", await relay.GetStringAsync("/back", token));
    });

    // With no Application Insights connection string, which only a deployment has.
    [LocalRunFact]
    public Task Platform() => VerifyAsync(typeof(PlatformAppHost), "api", "worker");

    [LocalRunFact]
    public Task Stacks() => VerifyAsync(typeof(StacksAppHost));

    [LocalRunFact]
    public Task Options() => VerifyAsync(typeof(OptionsAppHost), "options-api");

    [LocalRunFact]
    public Task Network() => VerifyAsync(typeof(NetworkAppHost), "netapi");

    [LocalRunFact]
    public Task Private() => VerifyAsync(typeof(PrivateAppHost), "privapi");

    [LocalRunFact]
    public Task Functions() => VerifyAsync(typeof(FunctionsAppHost), "api", "reader");

    [LocalRunFact]
    public Task FunctionsWithItsOwnHostStorage() => VerifyAsync(typeof(FunctionsAppHost), ["--E2E:HostStorage=own"], ["api"]);

    [LocalRunFact]
    public Task WebApp() => VerifyAsync(typeof(WebAppAppHost), "web");

    [LocalRunFact]
    public Task AppServiceOptions() =>
        VerifyAsync(typeof(AppServiceOptionsAppHost), ["--Parameters:apikey=local-run-only"], ["optionsapi"]);

    [LocalRunFact]
    public Task WebAppWithAnExtraApiWorkerAndJob() =>
        VerifyAsync(typeof(WebAppAppHost), ["--E2E:Extra=true", "--E2E:Work=true"], ["web"]);

    // Front Door and API Management have no part in a local run: the apps behind them run and answer directly.
    [LocalRunFact]
    public Task FrontDoor() => EchoAsync(typeof(FrontDoorAppHost), "fdaca", "fdsite");

    [LocalRunFact]
    public Task ApiManagement() => EchoAsync(typeof(ApiManagementAppHost), "apimback");

    [LocalRunFact]
    public Task Edge() => VerifyAsync(typeof(EdgeAppHost), "edgeweb");

    private static async Task EchoAsync(Type appHost, params string[] resources)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var builder = await DistributedApplicationTestingBuilder.CreateAsync(appHost, timeout.Token);
        await using var app = await builder.BuildAsync(timeout.Token);
        await app.StartAsync(timeout.Token);
        foreach (var resource in resources)
        {
            await app.Services.GetRequiredService<ResourceNotificationService>()
                .WaitForResourceHealthyAsync(resource, timeout.Token);
            using var client = app.CreateHttpClient(resource, "http");
            Assert.Contains("\"id\":\"local\"", await client.GetStringAsync("/echo/local", timeout.Token), StringComparison.Ordinal);
        }
    }

    // The client id comes from configuration, and nothing is provisioned: the registration is hidden.
    [LocalRunFact]
    public async Task AzureAd()
    {
        var clientId = Guid.NewGuid().ToString();
        var model = await DistributedApplicationTestingBuilder.CreateAsync(typeof(AzureAdAppHost), [$"--AzureAd:ClientId={clientId}"]);
        Assert.Single(model.Resources, resource => resource.Name == "azuread-registration");
        await WithAppAsync(typeof(AzureAdAppHost), [$"--AzureAd:ClientId={clientId}"], "azuread-api", async (app, token) =>
        {
            var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
            Assert.True(notifications.TryGetCurrentState("azuread-registration", out var registration) && registration.Snapshot.IsHidden,
                "The registration shows in the dashboard.");
            using var client = app.CreateHttpClient("azuread-api", "http");
            using var response = await client.GetAsync("/verify", token);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
            Assert.Contains(clientId, await client.GetStringAsync("/clientid", token), StringComparison.Ordinal);
        });
    }

    [LocalRunFact]
    public Task Sandboxes() => VerifyAsync(typeof(SandboxesAppHost), "sbx-user-e");

    /// <summary>
    /// Resources without a local counterpart, or not told to run one: the AppHost starts, and whatever references
    /// one fails to start with the message that says why.
    /// </summary>
    [LocalRunFact]
    public async Task ResourcesWithoutAnEmulator()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var builder = await DistributedApplicationTestingBuilder.CreateAsync(typeof(NoLocalAppHost), timeout.Token);
        await using var app = await builder.BuildAsync(timeout.Token);
        var logs = app.Services.GetRequiredService<ResourceLoggerService>();
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        var consumers = builder.Resources.OfType<ExecutableResource>().Where(r => r.Name.StartsWith("uses-", StringComparison.Ordinal)).ToList();
        Assert.Equal(11, consumers.Count);

        await app.StartAsync(timeout.Token);
        await notifications.WaitForResourceHealthyAsync("api", timeout.Token);
        Assert.True(notifications.TryGetCurrentState("registry", out var registry) && registry.Snapshot.IsHidden, "The registry shows in the dashboard.");

        var failures = new List<string>();
        foreach (var consumer in consumers)
        {
            await notifications.WaitForResourceAsync(consumer.Name, KnownResourceStates.FailedToStart, timeout.Token);
            var log = await ReadLogAsync(logs, consumer);
            if (!log.Contains("has not been generated yet", StringComparison.Ordinal))
            {
                failures.Add($"{consumer.Name}: {log}");
            }
        }

        Assert.Empty(failures);
    }

    // The log written so far, once no more of it arrives.
    private static async Task<string> ReadLogAsync(ResourceLoggerService logs, IResource resource)
    {
        var lines = new List<string>();
        using var quiet = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await foreach (var batch in logs.WatchAsync(resource).WithCancellation(quiet.Token))
            {
                lines.AddRange(batch.Select(line => line.Content));
            }
        }
        catch (OperationCanceledException)
        {
        }

        return string.Join('\n', lines);
    }

    private static Task VerifyAsync(Type appHost, params string[] resources) => VerifyAsync(appHost, [], resources);

    private static async Task VerifyAsync(Type appHost, string[] args, string[] resources)
    {
        // Long enough to pull the emulator images the first time.
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));

        var builder = await DistributedApplicationTestingBuilder.CreateAsync(appHost, args, timeout.Token);
        await using var app = await builder.BuildAsync(timeout.Token);
        await app.StartAsync(timeout.Token);
        foreach (var resource in resources.Length > 0 ? resources : ["api"])
        {
            await app.Services.GetRequiredService<ResourceNotificationService>()
                .WaitForResourceHealthyAsync(resource, timeout.Token);

            using var client = app.CreateHttpClient(resource, "http");
            client.Timeout = TimeSpan.FromMinutes(5);
            using var response = await client.GetAsync("/verify", timeout.Token);
            var body = await response.Content.ReadAsStringAsync(timeout.Token);

            Assert.True(response.IsSuccessStatusCode, $"{resource}: {body}");
        }
    }
}

/// <summary>
/// Skipped unless <c>E2E_LOCAL=1</c>: these need Docker and pull images, so <c>scripts/check.sh</c> only
/// builds them.
/// </summary>
internal sealed class LocalRunFactAttribute : FactAttribute
{
    public LocalRunFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("E2E_LOCAL") != "1")
        {
            Skip = "Set E2E_LOCAL=1 to run the local end-to-end tests (needs Docker).";
        }
    }
}

/// <summary>A local run test that also needs the name of a storage account in Azure.</summary>
internal sealed class ExistingStorageFactAttribute : FactAttribute
{
    public ExistingStorageFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("E2E_LOCAL") != "1"
            || Environment.GetEnvironmentVariable("E2E__RunAsExisting__Storage") is not { Length: > 0 })
        {
            Skip = "Set E2E_LOCAL=1 and E2E__RunAsExisting__Storage to run against that account.";
        }
    }
}
