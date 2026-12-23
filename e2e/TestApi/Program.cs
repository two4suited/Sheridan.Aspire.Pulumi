using TestApi;

var builder = WebApplication.CreateBuilder(args);

// One check per connection name the AppHost asks for in E2E__Checks. A name without a registration fails
// at startup, so that a resource can't go unchecked by a typo.
var names = (builder.Configuration["E2E:Checks"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
foreach (var name in names)
{
    Checks.Register(builder, name);
}

// Set on a frontend: the API behind it, whose checks count as its own.
var upstream = builder.Configuration["services:backend:http:0"];
builder.Services.AddHttpClient();

var app = builder.Build();

app.MapGet("/", () => "ok");
app.MapGet("/verify", async (IServiceProvider services, CancellationToken cancellationToken) =>
{
    // Together, so that one slow failure doesn't push the answer past the ingress and frontend timeouts.
    var results = (await Task.WhenAll(names.Select(name => Checks.RunAsync(services, name, cancellationToken)))).ToList();

    if (upstream is not null)
    {
        results.Add(await UpstreamAsync(services.GetRequiredService<IHttpClientFactory>(), upstream, cancellationToken));
    }

    // No checks means the AppHost is wired wrong, which must not pass.
    var passed = results.Count > 0 && results.TrueForAll(r => r.Passed);
    // Container Apps names the revision that answered, which tells a redeploy's answer from the old one's.
    var revision = Environment.GetEnvironmentVariable("CONTAINER_APP_REVISION");
    return Results.Json(new { passed, revision, results }, statusCode: passed ? 200 : 500);
});

app.Run();

static async Task<CheckResult> UpstreamAsync(IHttpClientFactory clients, string upstream, CancellationToken cancellationToken)
{
    try
    {
        using var client = clients.CreateClient();
        client.Timeout = TimeSpan.FromMinutes(3);
        using var response = await client.GetAsync($"{upstream}/verify", cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return new("backend", response.IsSuccessStatusCode, response.IsSuccessStatusCode ? null : body);
    }
    catch (Exception ex)
    {
        return new("backend", false, $"{ex.GetType().Name}: {ex.Message}");
    }
}
