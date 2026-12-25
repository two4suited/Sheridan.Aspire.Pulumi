using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Eventing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sheridan.Aspire.Pulumi.Azure.AppConfiguration;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Key Vault, Redis, PostgreSQL, App Configuration and Storage: references, credentials and local runs.</summary>
public sealed class DataResourceTests
{
    private const string Password = "s3cr3t-Value-42";
    private static readonly string ApiPath = TestProjects.Create("Data.Api.csproj");

    // The writer quotes every value and puts one key or list item on a line; the tests need neither.
    private static string Flat(string yaml) => string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public async Task An_app_that_only_uses_GetSecret_gets_roles_on_the_vault()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env"));
            var vault = builder.AddPulumiAzureKeyVault("vault", builder.Rg("vault"));
            builder.AddProject("api", ApiPath).WithEnvironment("KEY_URI", vault.GetSecret("existing"));
        });

        Assert.Contains("vaultenvKeyVaultAdministrator:", yaml);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_secret_holds_the_value_of_its_parameter_or_else_the_config_entry(bool hasValue)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            // An empty value counts as none.
            builder.Configuration["Parameters:api-key"] = hasValue ? "s3cret-value" : "";
            builder.AddPulumiStack("my-app", "dev").WithConfig("apiKey", "from-the-stack", secret: true);
            builder.AddPulumiAzureKeyVault("vault", builder.Rg("vault")).AddSecret("api-key", builder.AddParameter("api-key", secret: true));
        });

        var flat = Flat(yaml);
        Assert.DoesNotContain("s3cret-value", flat);
        Assert.Contains($"fn::secret: ${{{(hasValue ? "aspireSecretvaultSecretapiKeyValue" : "apiKey")}}}", flat);
        Assert.Equal(!hasValue, flat.Contains("apiKey: type: string secret: true"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_secret_is_deleted_with_its_vault_only_when_the_stack_creates_the_vault(bool existing)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.Configuration["Parameters:api-key"] = "s3cret-value";
            builder.AddPulumiStack("my-app", "dev");
            var vault = builder.AddPulumiAzureKeyVault("vault", builder.Rg("vault"))
                .WithDeployerRoleAssignments(AzureKeyVaultRole.KeyVaultSecretsOfficer)
                .AddSecret("api-key", builder.AddParameter("api-key", secret: true));
            if (existing) vault.AsExisting("shared-vault", "shared-rg");
        });

        var flat = Flat(yaml);
        Assert.Equal(!existing, flat.Contains("deletedWith: ${vault}"));
        Assert.Contains("dependsOn:", flat);
    }

    [Theory]
    [InlineData("cosmos")]
    [InlineData("postgres")]
    [InlineData("redis")]
    public async Task Secrets_of_an_integration_are_deleted_with_their_vault_and_keep_their_dependencies(string integration)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.Configuration["Parameters:pg-user"] = "dbadmin";
            builder.Configuration["Parameters:pg-password"] = Password;
            builder.AddPulumiStack("my-app", "dev");
            if (integration == "cosmos")
                builder.AddPulumiAzureCosmosDB("db", builder.Rg("db")).WithAccessKeyAuthentication();
            else if (integration == "postgres")
                builder.AddPulumiPostgreSQL("db", builder.Rg("db"))
                    .WithPasswordAuthentication(builder.AddParameter("pg-user"), builder.AddParameter("pg-password", secret: true));
            else
            {
                // The vault comes after the cache that writes into it.
                var cache = builder.AddPulumiAzureRedis("db", builder.Rg("db"));
                cache.WithAccessKeyAuthentication(builder.AddPulumiAzureKeyVault("kv", builder.Rg("kv")));
            }
        });

        var flat = Flat(yaml);
        var secrets = flat.Split("type: azure-native:keyvault:Secret").Length - 1;
        Assert.True(secrets > 0);
        Assert.Equal(secrets, flat.Split("deletedWith: ${").Length - 1);
        Assert.True(flat.Split("dependsOn:").Length - 1 >= (integration == "redis" ? 0 : secrets));
    }

    [Fact]
    public void GetSecret_uses_the_vault_uri_for_a_secret_the_app_host_does_not_add()
    {
        var builder = DistributedApplication.CreateBuilder();
        var key = builder.AddParameter("key", secret: true);
        var vault = builder.AddPulumiAzureKeyVault("vault", builder.Rg("vault")).AddSecret("Api-Key", key);

        static string Expression(IManifestExpressionProvider secret) => secret.ValueExpression;
        Assert.Equal($"{vault.Resource.VaultUri.ValueExpression}secrets/other", Expression(vault.GetSecret("other")));
        Assert.Contains("SecretApiKeyUri", Expression(vault.GetSecret("Api-Key")));
        Assert.Equal(Expression(vault.GetSecret("Api-Key")), Expression(vault.GetSecret("api-key")));
    }

    [Theory]
    [InlineData(false, "resourceGroupName: ${kvRg.name}", "vaultName: ${kv.name}")]
    [InlineData(true, "resourceGroupName: shared-rg", "vaultName: ${kvExisting.name}")]
    public async Task Redis_writes_its_secrets_in_the_resource_group_of_the_given_vault(bool existing, string group, string vaultName)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            var vault = builder.AddPulumiAzureKeyVault("kv", builder.Rg("kv"));
            if (existing) vault.PublishAsExisting("shared-kv", "shared-rg");
            builder.AddPulumiAzureRedis("cache", builder.Rg("cache")).WithAccessKeyAuthentication(vault);
        });

        var secret = Flat(yaml[yaml.IndexOf("  cacheConnectionStringSecret:", StringComparison.Ordinal)..]);
        Assert.StartsWith($"cacheConnectionStringSecret: type: azure-native:keyvault:Secret properties: {group} {vaultName}", secret);
    }

    private static Task<string> PostgresAsync(bool secretLogin, params (string Key, string Value)[] settings) => PublishRunner.YamlAsync(builder =>
    {
        foreach (var (key, value) in settings) builder.Configuration[$"Parameters:{key}"] = value;
        builder.AddPulumiStack("my-app", "dev");
        builder.AddPulumiPostgreSQL("pg", builder.Rg("pg"))
            .WithPasswordAuthentication(builder.AddParameter("pg-user", secret: secretLogin), builder.AddParameter("pg-password", secret: true));
    });

    [Fact]
    public async Task Postgres_credentials_are_the_parameter_values()
    {
        var yaml = Flat(await PostgresAsync(secretLogin: false, ("pg-user", "dbadmin"), ("pg-password", Password)));

        Assert.Contains("pgUser: type: string default: dbadmin", yaml);
        Assert.Contains("aspireSecretpgAdministratorPassword: type: string secret: true", yaml);
        Assert.Contains("administratorLogin: ${pgUser}", yaml);
        Assert.Contains("administratorLoginPassword: ${aspireSecretpgAdministratorPassword}", yaml);
        Assert.Contains("Username=${pgUser};Password=${aspireSecretpgAdministratorPassword}", yaml);
        Assert.DoesNotContain("pgPassword", yaml);
        Assert.DoesNotContain(Password, yaml);
    }

    [Fact]
    public async Task A_secret_postgres_login_is_not_written_to_the_program()
    {
        var yaml = Flat(await PostgresAsync(secretLogin: true, ("pg-user", "hidden-login"), ("pg-password", Password)));

        Assert.Contains("administratorLogin: ${aspireSecretpgAdministratorLogin}", yaml);
        Assert.DoesNotContain("hidden-login", yaml);
    }

    [Fact]
    public void Emulated_containers_and_queues_keep_the_account_key()
    {
        var builder = DistributedApplication.CreateBuilder();
        var storage = builder.AddPulumiStorage("storage", builder.Rg("storage")).RunAsEmulator();

        foreach (var (connection, end) in new[]
                 {
                     (storage.AddBlobContainer("uploads").Resource.ConnectionStringExpression, ";ContainerName=uploads;"),
                     (storage.AddQueue("jobs").Resource.ConnectionStringExpression, ";QueueName=jobs;"),
                 })
        {
            Assert.StartsWith("DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=", connection.ValueExpression);
            Assert.EndsWith(end, connection.ValueExpression);
            Assert.DoesNotContain(";;", connection.ValueExpression);
        }
    }

    public static TheoryData<string> LocalResources => ["postgres", "database", "database added later", "redis", "managed redis", "app configuration"];

    private static (IResourceBuilder<IResourceWithConnectionString> Resource, IResource Local) AddLocal(IDistributedApplicationBuilder builder, string kind)
    {
        switch (kind)
        {
            case "postgres":
                var server = builder.AddPulumiPostgreSQL("res", builder.Rg("res")).RunAsContainer();
                return (server, server.Resource.InnerResource!);
            case "database":
                var before = builder.AddPulumiPostgreSQL("pg", builder.Rg("pg"));
                var database = before.AddDatabase("res");
                before.RunAsContainer();
                return (database, database.Resource.InnerResource!);
            case "database added later":
                var later = builder.AddPulumiPostgreSQL("pg", builder.Rg("pg")).RunAsContainer().AddDatabase("res");
                return (later, later.Resource.InnerResource!);
            case "redis":
                var cache = builder.AddPulumiAzureRedis("res", builder.Rg("res")).RunAsContainer();
                return (cache, builder.Resources.OfType<RedisResource>().Single());
            case "managed redis":
                var managed = builder.AddPulumiAzureManagedRedis("res", builder.Rg("res")).RunAsContainer();
                return (managed, builder.Resources.OfType<RedisResource>().Single());
            default:
                var store = builder.AddPulumiAppConfiguration("res", builder.Rg("res")).RunAsEmulator();
                return (store, store.Resource.Emulator!);
        }
    }

    /// <summary>Aspire names the containers at the start event and wants to know its tools for that, although nothing is started here.</summary>
    private static IDistributedApplicationBuilder LocalBuilder()
    {
        var builder = DistributedApplication.CreateBuilder();
        builder.Configuration["DcpPublisher:CliPath"] = "not-used";
        builder.Configuration["DcpPublisher:DashboardPath"] = "not-used";
        return builder;
    }

    [Theory]
    [MemberData(nameof(LocalResources))]
    public async Task A_resource_that_runs_as_a_container_follows_it_and_apps_wait_for_it(string kind)
    {
        var builder = LocalBuilder();
        var (resource, local) = AddLocal(builder, kind);
        var api = builder.AddProject("api", ApiPath).WithReference(resource);
        using var app = builder.Build();
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await builder.Eventing.PublishAsync(new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()), timeout.Token);
        Assert.Single(api.Resource.Annotations.OfType<WaitAnnotation>(), w => w.Resource == resource.Resource);

        // Not blocking, because PostgreSQL's own subscriber wants to connect to the server.
        await builder.Eventing.PublishAsync(new ResourceReadyEvent(local, app.Services), EventDispatchBehavior.NonBlockingConcurrent, timeout.Token);
        await notifications.WaitForResourceAsync("res", KnownResourceStates.Running, timeout.Token);

        await notifications.PublishUpdateAsync(local, s => s with { State = KnownResourceStates.FailedToStart });
        await notifications.WaitForResourceAsync("res", KnownResourceStates.FailedToStart, timeout.Token);

        // Started again; an unhealthy container runtime then passes without a new ready event.
        await notifications.PublishUpdateAsync(local, s => s with { State = KnownResourceStates.Running });
        await builder.Eventing.PublishAsync(new ResourceReadyEvent(local, app.Services), EventDispatchBehavior.NonBlockingConcurrent, timeout.Token);
        await notifications.WaitForResourceAsync("res", KnownResourceStates.Running, timeout.Token);
        await notifications.PublishUpdateAsync(local, s => s with { State = KnownResourceStates.RuntimeUnhealthy });
        await notifications.WaitForResourceAsync("res", KnownResourceStates.FailedToStart, timeout.Token);
        await notifications.PublishUpdateAsync(local, s => s with { State = KnownResourceStates.Running });
        await notifications.WaitForResourceAsync("res", KnownResourceStates.Running, timeout.Token);
    }

    [Fact]
    public async Task The_resource_is_running_after_the_ready_handlers_of_its_container()
    {
        var builder = LocalBuilder();
        var states = new List<string?>();
        var store = builder.AddPulumiAppConfiguration("res", builder.Rg("res")).RunAsEmulator(emulator => emulator.OnResourceReady(async (_, @event, ct) =>
        {
            await Task.Delay(100, ct);
            states.Add(@event.Services.GetRequiredService<ResourceNotificationService>().TryGetCurrentState("res", out var current) ? current.Snapshot.State?.Text : null);
        }));
        using var app = builder.Build();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await builder.Eventing.PublishAsync(new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()), timeout.Token);
        await builder.Eventing.PublishAsync(new ResourceReadyEvent(store.Resource.Emulator!, app.Services), timeout.Token);

        Assert.NotEqual(KnownResourceStates.Running, Assert.Single(states));
        await app.Services.GetRequiredService<ResourceNotificationService>().WaitForResourceAsync("res", KnownResourceStates.Running, timeout.Token);
    }

    [Fact]
    public async Task A_ready_handler_that_throws_fails_the_resource()
    {
        var builder = LocalBuilder();
        var store = builder.AddPulumiAppConfiguration("res", builder.Rg("res")).RunAsEmulator(emulator => emulator.OnResourceReady((_, _, _) => throw new InvalidOperationException("seeding failed")));
        // The endpoint of a container that isn't started never answers.
        foreach (var check in store.Resource.Emulator!.Annotations.OfType<HealthCheckAnnotation>().ToList()) store.Resource.Emulator!.Annotations.Remove(check);
        using var app = builder.Build();
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        // Aspire's own service that raises the ready event of a running resource.
        var health = (IHostedService)app.Services.GetRequiredService(
            typeof(DistributedApplication).Assembly.GetType("Aspire.Hosting.Health.ResourceHealthCheckService", throwOnError: true)!);
        await health.StartAsync(timeout.Token);

        await builder.Eventing.PublishAsync(new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()), timeout.Token);
        await notifications.PublishUpdateAsync(store.Resource.Emulator!, s => s with { State = KnownResourceStates.Running });

        await notifications.WaitForResourceAsync("res", KnownResourceStates.FailedToStart, timeout.Token);
    }

    [Fact]
    public async Task A_container_that_stopped_or_is_stopping_does_not_make_the_resource_running()
    {
        var builder = LocalBuilder();
        var store = builder.AddPulumiAppConfiguration("res", builder.Rg("res")).RunAsEmulator();
        using var app = builder.Build();
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await builder.Eventing.PublishAsync(new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()), timeout.Token);

        await notifications.PublishUpdateAsync(store.Resource.Emulator!, s => s with { State = KnownResourceStates.RuntimeUnhealthy });
        await notifications.WaitForResourceAsync("res", KnownResourceStates.FailedToStart, timeout.Token);
        await builder.Eventing.PublishAsync(new ResourceReadyEvent(store.Resource.Emulator!, app.Services), timeout.Token);
        await notifications.PublishUpdateAsync(store.Resource.Emulator!, s => s with { State = KnownResourceStates.Stopping });
        await Task.Delay(200, timeout.Token);

        Assert.True(notifications.TryGetCurrentState("res", out var current));
        Assert.Equal(KnownResourceStates.FailedToStart, current.Snapshot.State?.Text);
    }

    [Fact]
    public async Task A_database_fails_with_its_container()
    {
        var builder = LocalBuilder();
        var server = builder.AddPulumiPostgreSQL("pg", builder.Rg("pg")).RunAsContainer();
        var api = builder.AddProject("api", ApiPath).WithReference(server.AddDatabase("appdb"));
        using var app = builder.Build();
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await builder.Eventing.PublishAsync(new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()), timeout.Token);
        Assert.Single(api.Resource.Annotations.OfType<WaitAnnotation>(), w => w.Resource == server.Resource);
        await notifications.PublishUpdateAsync(server.Resource.InnerResource!, s => s with { State = KnownResourceStates.Exited });

        await notifications.WaitForResourceAsync("appdb", KnownResourceStates.FailedToStart, timeout.Token);
    }
}
