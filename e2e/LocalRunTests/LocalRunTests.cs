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

    private static async Task VerifyAsync(Type appHost)
    {
        // Long enough to pull the emulator images the first time.
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));

        var builder = await DistributedApplicationTestingBuilder.CreateAsync(appHost, timeout.Token);
        await using var app = await builder.BuildAsync(timeout.Token);
        await app.StartAsync(timeout.Token);
        await app.Services.GetRequiredService<ResourceNotificationService>()
            .WaitForResourceHealthyAsync("api", timeout.Token);

        using var client = app.CreateHttpClient("api", "http");
        using var response = await client.GetAsync("/verify", timeout.Token);
        var body = await response.Content.ReadAsStringAsync(timeout.Token);

        Assert.True(response.IsSuccessStatusCode, body);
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
