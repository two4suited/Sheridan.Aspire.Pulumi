using System.ComponentModel;
using ModelContextProtocol.Server;
using TestApi;

var builder = WebApplication.CreateBuilder(args);

// One check per connection name the AppHost asks for in E2E__Checks. A name without a registration fails
// at startup, so that a resource can't go unchecked by a typo.
var names = (builder.Configuration["E2E:Checks"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
foreach (var name in names)
{
    Checks.Register(builder, name);
}

// The APIs behind this one, whose checks count as its own: a frontend's backend, and a backend's extra API.
// E2E__Upstreams names them for an AppHost that renamed them.
var upstreams = (builder.Configuration["E2E:Upstreams"] ?? "backend,extra").Split(',')
    .Select(api => (Name: api, Url: builder.Configuration[$"services:{api}:http:0"]))
    .Where(api => api.Url is not null)
    .ToList();
builder.Services.AddHttpClient();
// Set on the app that Foundry calls as an MCP tool.
var mcp = builder.Configuration["E2E:Mcp"] == "true";
if (mcp)
{
    builder.Services.AddMcpServer().WithHttpTransport(options => options.Stateless = true).WithTools<EchoTools>();
}

// Set on the worker and the job, which read a queue instead of answering checks.
var role = builder.Configuration["E2E:Role"];
if (role is not null)
{
    Work.Register(builder, role);
}

var telemetry = Telemetry.Add(builder);

// Set on an app that sends to the event sources of a function app, to watch it scale.
var flood = builder.Configuration["E2E:Flood"] == "true";
if (flood)
{
    Flood.Register(builder);
}

// Apps this one reaches by name, through the service discovery variables WithReference sets.
var calls = (builder.Configuration["E2E:Calls"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);

var app = builder.Build();

if (role == "job")
{
    Environment.ExitCode = await Work.RunJobAsync(app.Services, CancellationToken.None);
    return;
}

app.MapGet("/", () => "ok");
if (builder.Configuration["E2E:Issuer"] is { Length: > 0 } issuer)
{
    Issuer.Map(app, issuer);
}

if (telemetry)
{
    // Only lower-case letters and digits, since anyone can call this while the app is deployed.
    app.MapPost("/telemetry/{marker:regex(^[a-z0-9]{{1,32}}$)}", (string marker, IServiceProvider services) =>
        Telemetry.Send(services, marker) ? Results.Ok() : Results.StatusCode(500));
}

if (flood)
{
    Flood.Map(app);
}

if (names.Contains("chat"))
{
    app.MapHub<ChatHub>("/chat");
}

// Set on an app that Web PubSub calls back: it accepts the service and answers a user event with its name.
if (builder.Configuration["E2E:Name"] is { Length: > 0 } self)
{
    app.MapMethods("/eventhandler/{event}", ["OPTIONS"], (HttpResponse response) =>
    {
        response.Headers["WebHook-Allowed-Origin"] = "*";
        return Results.Ok();
    });
    app.MapPost("/eventhandler/{event}", async (HttpRequest request) =>
    {
        using var reader = new StreamReader(request.Body);
        return Results.Text($"{self}:{await reader.ReadToEndAsync()}");
    });
}


// For what stands in front of an app: which app answered, the path parameter it got, and the headers a gateway or
// Front Door added. Only those headers, since the endpoint is public.
app.MapGet("/echo/{id}", (string id, HttpRequest request) => Results.Json(new
{
    id,
    app = Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME"),
    revision = Environment.GetEnvironmentVariable("CONTAINER_APP_REVISION"),
    headers = request.Headers
        .Where(h => h.Key.StartsWith("x-e2e-", StringComparison.OrdinalIgnoreCase) || h.Key.Equals("X-Azure-FDID", StringComparison.OrdinalIgnoreCase))
        .ToDictionary(h => h.Key.ToLowerInvariant(), h => h.Value.ToString()),
}));

// For the liveness and readiness probes: Aspire refuses two checks of one path on a resource.
app.MapGet("/alive", () => "ok");
app.MapGet("/ready", () => "ok");

if (mcp)
{
    app.MapMcp("/mcp");
}

app.MapGet("/verify", async (IServiceProvider services, CancellationToken cancellationToken) =>
{
    // Together, so that one slow failure doesn't push the answer past the ingress and frontend timeouts.
    var results = (await Task.WhenAll(names.Select(name => Checks.RunAsync(services, name, cancellationToken)))).ToList();

    foreach (var (name, url) in upstreams)
    {
        results.Add(await UpstreamAsync(services.GetRequiredService<IHttpClientFactory>(), name, url!, cancellationToken));
    }

    foreach (var call in calls)
    {
        results.Add(await CallAsync(services.GetRequiredService<IHttpClientFactory>(), call, builder.Configuration[$"services:{call}:http:0"], cancellationToken));
    }

    // No checks means the AppHost is wired wrong, which must not pass.
    var passed = results.Count > 0 && results.TrueForAll(r => r.Passed);
    // Container Apps names the revision that answered, which tells a redeploy's answer from the old one's.
    var revision = Environment.GetEnvironmentVariable("CONTAINER_APP_REVISION");
    return Results.Json(new { passed, revision, results }, statusCode: passed ? 200 : 500);
});

// The address the app is seen at from outside, to compare with the NAT gateway's. Only for AppHosts/Network.
if (names.Contains("network"))
{
    app.MapGet("/egress", async (CancellationToken cancellationToken) => await NetworkChecks.EgressAddressAsync(cancellationToken));
}

// The client id the app was given, which is public, to compare with the registration's. Only for AppHosts/AzureAd.
if (names.Contains("appregistration"))
{
    app.MapGet("/clientid", (IConfiguration configuration) => Results.Json(new { clientId = configuration["AzureAd:ClientId"] }));
}

app.Run();

static async Task<CheckResult> CallAsync(IHttpClientFactory clients, string name, string? url, CancellationToken cancellationToken)
{
    if (url is null)
    {
        return new(name, false, $"services__{name}__http__0 is not set.");
    }

    try
    {
        using var client = clients.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(30);
        using var response = await client.GetAsync(url, cancellationToken);
        return new(name, response.IsSuccessStatusCode, response.IsSuccessStatusCode ? null : $"{(int)response.StatusCode} from {url}");
    }
    catch (Exception ex)
    {
        return new(name, false, $"{ex.GetType().Name}: {ex.Message}");
    }
}

static async Task<CheckResult> UpstreamAsync(IHttpClientFactory clients, string name, string upstream, CancellationToken cancellationToken)
{
    try
    {
        using var client = clients.CreateClient();
        client.Timeout = TimeSpan.FromMinutes(3);
        using var response = await client.GetAsync($"{upstream}/verify", cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return new(name, response.IsSuccessStatusCode, response.IsSuccessStatusCode ? null : body);
    }
    catch (Exception ex)
    {
        return new(name, false, $"{ex.GetType().Name}: {ex.Message}");
    }
}

[McpServerToolType]
internal sealed class EchoTools
{
    [McpServerTool, Description("Returns the message it is given.")]
    public static string Echo(string message) => $"e2e-echo:{message}";
}
