using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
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
    public Task PostgreSQL() => VerifyAsync(typeof(PostgreSQLAppHost));

    [LocalRunFact]
    public Task Redis() => VerifyAsync(typeof(RedisAppHost));

    [LocalRunFact]
    public Task ServiceBus() => VerifyAsync(typeof(ServiceBusAppHost));

    [LocalRunFact]
    public Task AppConfiguration() => VerifyAsync(typeof(AppConfigurationAppHost));

    [LocalRunFact]
    public Task Stacks() => VerifyAsync(typeof(StacksAppHost));

    [LocalRunFact]
    public Task Options() => VerifyAsync(typeof(OptionsAppHost), "options-api");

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

    /// <summary>
    /// Resources with no local counterpart: the AppHost starts, and whatever references one fails to start with
    /// the message that says why.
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
        Assert.Equal(10, consumers.Count);

        await app.StartAsync(timeout.Token);
        await notifications.WaitForResourceHealthyAsync("api", timeout.Token);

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
