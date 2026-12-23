using TestApi;

var builder = WebApplication.CreateBuilder(args);

// One check per connection name the AppHost asks for in E2E__Checks. A name without a registration fails
// at startup, so that a resource can't go unchecked by a typo.
var names = (builder.Configuration["E2E:Checks"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
foreach (var name in names)
{
    Checks.Register(builder, name);
}

var app = builder.Build();

app.MapGet("/", () => "ok");
app.MapGet("/verify", async (IServiceProvider services, CancellationToken cancellationToken) =>
{
    var results = new List<CheckResult>();
    foreach (var name in names)
    {
        results.Add(await Checks.RunAsync(services, name, cancellationToken));
    }

    // No checks means the AppHost is wired wrong, which must not pass.
    var passed = results.Count > 0 && results.TrueForAll(r => r.Passed);
    // Container Apps names the revision that answered, which tells a redeploy's answer from the old one's.
    var revision = Environment.GetEnvironmentVariable("CONTAINER_APP_REVISION");
    return Results.Json(new { passed, revision, results }, statusCode: passed ? 200 : 500);
});

app.Run();
