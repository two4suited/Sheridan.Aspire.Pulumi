using System.Text.Json.Nodes;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Eventing;
using Microsoft.Extensions.DependencyInjection;
using Sheridan.Aspire.Pulumi.Azure;
using Sheridan.Aspire.Pulumi.Azure.EventHubs;
using Sheridan.Aspire.Pulumi.Azure.SignalR;
using Sheridan.Aspire.Pulumi.Azure.WebPubSub;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>RunAsContainer of Azure SQL and RunAsEmulator of Event Hubs, SignalR and Web PubSub.</summary>
public sealed class LocalRunContainerTests
{
    private static readonly string ApiPath = TestProjects.Create("LocalRun.Api.csproj");

    private static IDistributedApplicationBuilder PublishBuilder() =>
        DistributedApplication.CreateBuilder(new DistributedApplicationOptions { Args = ["--operation", "publish", "--output-path", Path.GetTempPath()] });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sql_RunAsContainer_switches_the_server_and_its_databases_to_the_container(bool databaseFirst)
    {
        var builder = DistributedApplication.CreateBuilder();
        var sql = builder.AddPulumiAzureSqlServer("sql", builder.Rg("sql"));
        var early = databaseFirst ? sql.AddDatabase("appdb", "app") : null;
        sql.RunAsContainer();
        var database = early ?? sql.AddDatabase("appdb", "app");

        var container = Assert.Single(builder.Resources.OfType<SqlServerServerResource>());
        Assert.Equal("sql-container", container.Name);
        Assert.Same(container, sql.Resource.InnerResource);
        Assert.Equal("app", Assert.Single(builder.Resources.OfType<SqlServerDatabaseResource>()).DatabaseName);
        // No stack is bound: the container form must not read any Pulumi stack output.
        Assert.Equal(container.ConnectionStringExpression.ValueExpression, sql.Resource.ConnectionStringExpression.ValueExpression);
        Assert.Contains("Initial Catalog=app", database.Resource.InnerResource!.ConnectionStringExpression.ValueExpression);
        Assert.Equal(database.Resource.InnerResource.ConnectionStringExpression.ValueExpression, database.Resource.ConnectionStringExpression.ValueExpression);
    }

    [Fact]
    public void Sql_RunAsContainer_twice_throws_and_does_nothing_when_publishing()
    {
        var builder = DistributedApplication.CreateBuilder();
        var sql = builder.AddPulumiAzureSqlServer("sql", builder.Rg("sql")).RunAsContainer();
        Assert.Throws<InvalidOperationException>(() => sql.RunAsContainer());

        var publish = PublishBuilder();
        var published = publish.AddPulumiAzureSqlServer("sql", publish.Rg("sql")).RunAsContainer(_ => Assert.Fail("not in publish mode"));
        published.AddDatabase("appdb");
        Assert.False(published.Resource.IsContainer);
        Assert.Empty(publish.Resources.OfType<ContainerResource>());
    }

    [Fact]
    public void EventHubs_RunAsEmulator_adds_the_emulator_and_Azurite_and_switches_the_connection_strings()
    {
        var builder = DistributedApplication.CreateBuilder();
        var events = builder.AddPulumiEventHubs("events", builder.Rg("events"));
        var early = events.AddHub("orders");
        events.RunAsEmulator(e => e.WithHostPort(15672));
        var late = early.AddConsumerGroup("audit");

        var emulator = events.Resource.Emulator!;
        Assert.Equal("events-emulator", emulator.Name);
        Assert.Equal("events-storage", emulator.Storage!.Name);
        Assert.Contains(emulator.Annotations.OfType<WaitAnnotation>(), w => w.Resource == emulator.Storage);
        Assert.Equal(15672, emulator.Annotations.OfType<EndpointAnnotation>().Single(e => e.Name == "emulator").Port);

        var connection = events.Resource.ConnectionStringExpression.ValueExpression;
        Assert.StartsWith("Endpoint=sb://{events-emulator.bindings.emulator.", connection);
        Assert.EndsWith(";UseDevelopmentEmulator=true", connection);
        Assert.EndsWith(";EntityPath=orders", early.Resource.ConnectionStringExpression.ValueExpression);
        Assert.EndsWith(";EntityPath=orders;ConsumerGroup=audit", late.Resource.ConnectionStringExpression.ValueExpression);
        Assert.Throws<InvalidOperationException>(() => events.RunAsEmulator());
    }

    [Fact]
    public void EventHubs_emulator_configuration_lists_the_hubs_and_consumer_groups()
    {
        var builder = DistributedApplication.CreateBuilder();
        var events = builder.AddPulumiEventHubs("events", builder.Rg("events")).RunAsEmulator();
        events.AddHub("orders", "orders-hub").AddConsumerGroup("audit");
        events.AddHub("clicks").WithProperties(h => h.PartitionCount = 4);

        var expected = """
            {"UserConfig":{"NamespaceConfig":[{"Type":"EventHub","Name":"emulatorNs1","Entities":[
            {"Name":"orders-hub","PartitionCount":1,"ConsumerGroups":[{"Name":"audit"}]},
            {"Name":"clicks","PartitionCount":4,"ConsumerGroups":[]}]}],"LoggingConfig":{"Type":"File"}}}
            """;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), events.Resource.Emulator!.CreateConfiguration()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EventHubs_emulator_gives_Functions_and_the_clients_a_connection_string(bool emulated)
    {
        var builder = DistributedApplication.CreateBuilder();
        var events = builder.AddPulumiEventHubs("events", builder.Rg("events"));
        if (emulated) events.RunAsEmulator();
        var group = events.AddHub("orders").AddConsumerGroup("audit");
        var settings = new Dictionary<string, object>();

        ((IPulumiFunctionsBindingSource)group.Resource).ApplyFunctionsConfiguration(settings, "audit");

        const string client = "Aspire__Azure__Messaging__EventHubs__EventProcessorClient__audit__";
        var property = emulated ? "ConnectionString" : "FullyQualifiedNamespace";
        Assert.Equal(!emulated, settings.ContainsKey("audit__fullyQualifiedNamespace"));
        Assert.Equal(emulated, settings.ContainsKey("audit"));
        var value = settings[emulated ? "audit" : "audit__fullyQualifiedNamespace"];
        Assert.Same(value, settings[client + property]);
        Assert.False(settings.ContainsKey(client + (emulated ? "FullyQualifiedNamespace" : "ConnectionString")));
        Assert.Equal("orders", settings[client + "EventHubName"]);
        Assert.Equal("audit", settings[client + "ConsumerGroup"]);
        if (emulated)
            Assert.EndsWith(";UseDevelopmentEmulator=true", Assert.IsType<ReferenceExpression>(value).ValueExpression);
        else
            Assert.Equal(events.Resource.EventHubsEndpoint.ValueExpression, Assert.IsType<PulumiOutputReference>(value).ValueExpression);
    }

    [Fact]
    public async Task EventHubs_emulator_file_has_the_callbacks_changes()
    {
        var builder = DistributedApplication.CreateBuilder();
        var events = builder.AddPulumiEventHubs("events", builder.Rg("events"))
            .RunAsEmulator(e => e.WithConfiguration(json => json["UserConfig"]!["LoggingConfig"]!["Type"] = "Console"));
        events.AddHub("orders");

        var file = await EmulatorFileAsync(builder, events.Resource.Emulator!, "/Eventhubs_Emulator/ConfigFiles");

        Assert.Equal("Config.json", file.Name);
        var config = JsonNode.Parse(file.Contents!)!["UserConfig"]!;
        Assert.Equal("Console", (string?)config["LoggingConfig"]!["Type"]);
        Assert.Equal("orders", (string?)config["NamespaceConfig"]![0]!["Entities"]![0]!["Name"]);
    }

    [Fact]
    public async Task EventHubs_emulator_uses_a_configuration_file_as_it_is()
    {
        var builder = DistributedApplication.CreateBuilder();
        // No hub and a callback: neither matters with a file of one's own.
        var events = builder.AddPulumiEventHubs("events", builder.Rg("events")).RunAsEmulator(e => e
            .WithConfigurationFile("/my/Config.json")
            .WithConfiguration(_ => Assert.Fail("not for a file")));

        var file = await EmulatorFileAsync(builder, events.Resource.Emulator!, "/Eventhubs_Emulator/ConfigFiles");

        Assert.Equal("Config.json", file.Name);
        Assert.Equal("/my/Config.json", file.SourcePath);
        Assert.Null(file.Contents);
    }

    [Fact]
    public async Task EventHubs_emulator_without_a_hub_says_so_unless_a_callback_adds_one()
    {
        var builder = DistributedApplication.CreateBuilder();
        var events = builder.AddPulumiEventHubs("events", builder.Rg("events")).RunAsEmulator();
        var added = builder.AddPulumiEventHubs("others", builder.Rg("others")).RunAsEmulator(e => e.WithConfiguration(json =>
            json["UserConfig"]!["NamespaceConfig"]![0]!["Entities"]!.AsArray()
                .Add(JsonNode.Parse("""{"Name":"own","PartitionCount":1,"ConsumerGroups":[]}"""))));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EmulatorFileAsync(builder, events.Resource.Emulator!, "/Eventhubs_Emulator/ConfigFiles"));
        Assert.Contains("'events'", error.Message);
        await EmulatorFileAsync(builder, added.Resource.Emulator!, "/Eventhubs_Emulator/ConfigFiles");
    }

    [Fact]
    public async Task WebPubSub_emulator_file_is_the_settings_of_the_hubs()
    {
        var builder = DistributedApplication.CreateBuilder();
        var service = builder.AddPulumiWebPubSub("pubsub", builder.Rg("pubsub")).RunAsEmulator();
        service.AddHub("chat").AddEventHandler("http://handler/");

        var file = await EmulatorFileAsync(builder, service.Resource.Emulator!, "/app");

        Assert.Equal("appsettings.json", file.Name);
        var handler = JsonNode.Parse(file.Contents!)!["WebPubSub"]!["Hubs"]!["chat"]!["EventHandlers"]![0]!;
        Assert.Equal("http://handler/", (string?)handler["UrlTemplate"]);
    }

    // What Aspire copies into the emulator's container when it creates it.
    private static async Task<ContainerFile> EmulatorFileAsync(
        IDistributedApplicationBuilder builder, ContainerResource emulator, string path)
    {
        var files = Assert.Single(emulator.Annotations.OfType<ContainerFileSystemCallbackAnnotation>());
        Assert.Equal(path, files.DestinationPath);
        using var services = new ServiceCollection().AddSingleton(builder.ExecutionContext).BuildServiceProvider();
        var items = await files.Callback(
            new ContainerFileSystemCallbackContext { Model = emulator, Services = services }, CancellationToken.None);
        return Assert.IsType<ContainerFile>(Assert.Single(items));
    }

    [Fact]
    public void SignalR_RunAsEmulator_switches_the_connection_string()
    {
        var builder = DistributedApplication.CreateBuilder();
        var signalr = builder.AddPulumiSignalR("chat", builder.Rg("chat"), AzureSignalRServiceMode.Serverless).RunAsEmulator();

        Assert.Equal("chat-emulator", signalr.Resource.Emulator!.Name);
        var connection = signalr.Resource.ConnectionStringExpression.ValueExpression;
        Assert.StartsWith("Endpoint={chat-emulator.bindings.emulator.url};AccessKey=", connection);
        Assert.EndsWith(";Version=1.0;", connection);
        Assert.Equal("{chat-emulator.bindings.emulator.url}", signalr.Resource.UriExpression.ValueExpression);
        Assert.Throws<InvalidOperationException>(() => signalr.RunAsEmulator());
    }

    [Fact]
    public async Task WebPubSub_RunAsEmulator_configures_hubs_and_handlers_added_before_and_after()
    {
        var builder = DistributedApplication.CreateBuilder();
        var service = builder.AddPulumiWebPubSub("pubsub", builder.Rg("pubsub"));
        service.AddHub("early");
        service.RunAsEmulator();
        var chat = service.AddHub("chat").AddEventHandler("http://handler/api/{event}", systemEvents: ["connect"]);

        Assert.StartsWith("Endpoint={pubsub-emulator.bindings.emulator.url};AccessKey=", chat.Resource.ConnectionStringExpression.ValueExpression);
        Assert.EndsWith(";Version=1.0;Hub=chat", chat.Resource.ConnectionStringExpression.ValueExpression);

        var config = await service.Resource.Emulator!.CreateConfigurationAsync(builder.ExecutionContext, CancellationToken.None);
        var expected = """
            {"WebPubSub":{"Hubs":{"early":{"EventHandlers":[]},
            "chat":{"EventHandlers":[{"UrlTemplate":"http://handler/api/{event}","EventPattern":"*","SystemEvents":["connect"]}]}}}}
            """;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), config), config.ToJsonString());
    }

    [Fact]
    public async Task WebPubSub_emulator_rejects_handler_authentication()
    {
        var builder = DistributedApplication.CreateBuilder();
        var service = builder.AddPulumiWebPubSub("pubsub", builder.Rg("pubsub")).RunAsEmulator();
        service.AddHub("chat").AddEventHandler("http://handler/", authSettings: new AzureWebPubSubUpstreamAuthSettings { ManagedIdentityResource = "api://x" });

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            service.Resource.Emulator!.CreateConfigurationAsync(builder.ExecutionContext, CancellationToken.None));
    }

    [Theory]
    [InlineData("eventhubs")]
    [InlineData("signalr")]
    [InlineData("webpubsub")]
    public void RunAsEmulator_does_nothing_when_publishing(string kind)
    {
        var builder = PublishBuilder();
        var emulated = kind switch
        {
            "eventhubs" => builder.AddPulumiEventHubs("res", builder.Rg("res")).RunAsEmulator().Resource.IsEmulator,
            "signalr" => builder.AddPulumiSignalR("res", builder.Rg("res")).RunAsEmulator().Resource.IsEmulator,
            _ => builder.AddPulumiWebPubSub("res", builder.Rg("res")).RunAsEmulator().Resource.IsEmulator,
        };

        Assert.False(emulated);
        Assert.Empty(builder.Resources.OfType<ContainerResource>());
    }

    public static TheoryData<string> LocalRuns => ["sql", "eventhubs", "signalr", "webpubsub"];

    // The two ways to run each resource locally, as separate calls on one resource.
    private static (Action Local, Action Existing, IResourceWithConnectionString Resource) LocalRun(IDistributedApplicationBuilder builder, string kind)
    {
        var group = builder.Rg("res");
        switch (kind)
        {
            case "sql":
                var sql = builder.AddPulumiAzureSqlServer("res", group);
                return (() => sql.RunAsContainer(), () => sql.RunAsExisting("shared"), sql.Resource);
            case "eventhubs":
                var events = builder.AddPulumiEventHubs("res", group);
                return (() => events.RunAsEmulator(), () => events.RunAsExisting("shared"), events.Resource);
            case "signalr":
                var signalr = builder.AddPulumiSignalR("res", group);
                return (() => signalr.RunAsEmulator(), () => signalr.RunAsExisting("shared"), signalr.Resource);
            default:
                var pubsub = builder.AddPulumiWebPubSub("res", group);
                return (() => pubsub.RunAsEmulator(), () => pubsub.RunAsExisting("shared"), pubsub.Resource);
        }
    }

    [Theory]
    [MemberData(nameof(LocalRuns))]
    public void A_local_container_and_RunAsExisting_refuse_each_other(string kind)
    {
        var builder = DistributedApplication.CreateBuilder();
        var (local, existing, resource) = LocalRun(builder, kind);
        local();
        var connection = resource.ConnectionStringExpression.ValueExpression;
        Assert.Contains("'res' can't use RunAsExisting", Assert.Throws<InvalidOperationException>(existing).Message);
        Assert.Equal(connection, resource.ConnectionStringExpression.ValueExpression);

        builder = DistributedApplication.CreateBuilder();
        (local, existing, resource) = LocalRun(builder, kind);
        existing();
        connection = resource.ConnectionStringExpression.ValueExpression;
        Assert.Contains("'res' is already configured with RunAsExisting", Assert.Throws<InvalidOperationException>(local).Message);
        Assert.Equal(connection, resource.ConnectionStringExpression.ValueExpression);
        // Refused before anything was added.
        Assert.Empty(builder.Resources.OfType<ContainerResource>());
    }

    [Theory]
    [MemberData(nameof(LocalRuns))]
    public void Publishing_ignores_both_ways_to_run_locally(string kind)
    {
        var builder = PublishBuilder();
        var (local, existing, resource) = LocalRun(builder, kind);
        var connection = resource.ConnectionStringExpression.ValueExpression;
        local();
        existing();
        Assert.Equal(connection, resource.ConnectionStringExpression.ValueExpression);
        Assert.Empty(builder.Resources.OfType<ContainerResource>());
    }

    [Theory]
    [MemberData(nameof(LocalRuns))]
    public async Task Running_locally_does_not_change_the_generated_program(string kind)
    {
        async Task<string> YamlAsync(bool runLocally) => await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env"));
            var (local, existing, resource) = LocalRun(b, kind);
            if (runLocally)
            {
                local();
                existing();
            }
            b.AddContainer("api", "nginx").WithReference(b.CreateResourceBuilder(resource));
        });
        Assert.Equal(await YamlAsync(false), await YamlAsync(true));
    }

    public static TheoryData<string> Children => ["sql database", "event hub", "consumer group", "web pubsub hub"];

    [Theory]
    [MemberData(nameof(Children))]
    public async Task A_child_resource_follows_the_container_and_apps_wait_for_it(string kind)
    {
        var builder = DistributedApplication.CreateBuilder();
        builder.Configuration["DcpPublisher:CliPath"] = "not-used";
        builder.Configuration["DcpPublisher:DashboardPath"] = "not-used";
        IResourceBuilder<IResourceWithConnectionString> resource;
        IResource local;
        switch (kind)
        {
            case "sql database":
                var database = builder.AddPulumiAzureSqlServer("sql", builder.Rg("sql")).RunAsContainer().AddDatabase("res");
                (resource, local) = (database, database.Resource.InnerResource!);
                break;
            case "web pubsub hub":
                var service = builder.AddPulumiWebPubSub("pubsub", builder.Rg("pubsub")).RunAsEmulator();
                (resource, local) = (service.AddHub("res"), service.Resource.Emulator!);
                break;
            default:
                var events = builder.AddPulumiEventHubs("events", builder.Rg("events")).RunAsEmulator();
                var hub = events.AddHub(kind == "event hub" ? "res" : "orders");
                (resource, local) = (kind == "event hub" ? hub : hub.AddConsumerGroup("res"), events.Resource.Emulator!);
                break;
        }
        var api = builder.AddProject("api", ApiPath).WithReference(resource);
        using var app = builder.Build();
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await builder.Eventing.PublishAsync(new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()), timeout.Token);
        Assert.Single(api.Resource.Annotations.OfType<WaitAnnotation>(), w => w.Resource == resource.Resource);

        // Not blocking, because SQL Server's own subscriber wants to connect to the server.
        await builder.Eventing.PublishAsync(new ResourceReadyEvent(local, app.Services), EventDispatchBehavior.NonBlockingConcurrent, timeout.Token);
        await notifications.WaitForResourceAsync("res", KnownResourceStates.Running, timeout.Token);
        await notifications.PublishUpdateAsync(local, s => s with { State = KnownResourceStates.FailedToStart });
        await notifications.WaitForResourceAsync("res", KnownResourceStates.FailedToStart, timeout.Token);
    }
}
