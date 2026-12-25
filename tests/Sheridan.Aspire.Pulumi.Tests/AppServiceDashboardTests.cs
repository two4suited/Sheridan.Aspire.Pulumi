using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Provisioning;
using Sheridan.Aspire.Pulumi.Azure;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class AppServiceDashboardTests
{
    private const string WebsiteContributor = "de139f84-1756-47ae-9be6-808fbbe84772";

    private static Task<string> YamlAsync(Action<IDistributedApplicationBuilder> apps, bool dashboard = true) =>
        PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("app", "dev");
            builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env")).WithDashboard(dashboard);
            apps(builder);
        });

    private static void Api(IDistributedApplicationBuilder builder) =>
        builder.AddContainer("api", "docker.io/library/nginx", "1.29").WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints();

    [Fact]
    public async Task With_the_dashboard_an_app_gets_the_telemetry_sidecar_and_the_dashboard_may_read_it()
    {
        var yaml = await YamlAsync(Api);

        Assert.Contains("linuxFxVersion: \"SITECONTAINERS\"", yaml);
        Assert.DoesNotContain("DOCKER|", yaml);
        Assert.Contains("azure-native:web:WebAppSiteContainer", yaml);
        Assert.Contains("docker.io/library/nginx:1.29", yaml);
        Assert.Contains("isMain: true", yaml);
        Assert.Contains("http://localhost:6001", yaml);
        Assert.Contains("WEBSITE_ENABLE_ASPIRE_OTEL_SIDECAR", yaml);
        Assert.Contains("OTEL_COLLECTOR_URL", yaml);
        Assert.Contains("OTEL_CLIENT_ID", yaml);
        Assert.Contains("apiSiteDashboardContributor", yaml);
        Assert.Contains(WebsiteContributor, yaml);
        Assert.Contains("${apiSite.id}", yaml);
        // A public image is pulled anonymously.
        Assert.DoesNotContain("authType", yaml);
    }

    [Fact]
    public async Task A_built_image_is_pulled_with_the_apps_identity()
    {
        var yaml = await YamlAsync(builder => builder.AddDockerfile("api", AppContext.BaseDirectory, "Dockerfile")
            .WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints());

        Assert.Contains("${envRegistry.loginServer}/api:", yaml);
        Assert.Contains("authType: \"UserAssigned\"", yaml);
        Assert.Contains("userManagedIdentityClientId", yaml);
    }

    [Fact]
    public async Task Without_the_dashboard_the_site_runs_the_image_itself()
    {
        var yaml = await YamlAsync(Api, dashboard: false);

        Assert.Contains("DOCKER|docker.io/library/nginx:1.29", yaml);
        Assert.DoesNotContain("WebAppSiteContainer", yaml);
        Assert.DoesNotContain("OTEL_", yaml);
        Assert.DoesNotContain("ASPIRE_ENVIRONMENT_NAME", yaml);
        Assert.DoesNotContain(WebsiteContributor, yaml);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_function_app_or_an_app_with_registry_credentials_gets_no_sidecar(bool function)
    {
        var yaml = await YamlAsync(builder =>
        {
            var api = builder.AddContainer("api", "registry.example.com/api", "1").WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints();
            if (function) api.WithAnnotation(new PulumiFunctionAppAnnotation());
            else api.WithEnvironment("DOCKER_REGISTRY_SERVER_URL", "https://registry.example.com");
        });

        Assert.Contains("DOCKER|registry.example.com/api:1", yaml);
        Assert.DoesNotContain("WebAppSiteContainer", yaml);
        Assert.DoesNotContain("localhost:6001", yaml);
        Assert.Contains("apiSiteDashboardContributor", yaml);
    }

    [Fact]
    public async Task The_site_container_can_be_customized()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("app", "dev");
            builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env"))
                .ConfigureInfrastructure(infra => infra.GetSiteContainer("api").Set("startUpCommand", "serve --now"));
            Api(builder);
        });

        Assert.Contains("serve --now", yaml);
    }

    private static Task<string> ConfiguredAsync(Action<PulumiAppServiceInfrastructure> configure, Action<IResourceBuilder<ContainerResource>>? app = null, bool dashboard = true, string? cloud = null) =>
        PublishRunner.YamlAsync(builder =>
        {
            var stack = builder.AddPulumiStack("app", "dev");
            if (cloud is not null) stack.WithConfig("azure-native:environment", cloud);
            builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env")).WithDashboard(dashboard).ConfigureInfrastructure(configure);
            var api = builder.AddContainer("api", "docker.io/library/nginx", "1.29").WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints();
            app?.Invoke(api);
        });

    private static void AssertClassic(string yaml, string image = "docker.io/library/nginx:1.29")
    {
        Assert.Contains($"DOCKER|{image}", yaml);
        Assert.DoesNotContain("apiSiteContainer", yaml);
        Assert.DoesNotContain("localhost:6001", yaml);
        Assert.DoesNotContain("WEBSITE_ENABLE_ASPIRE_OTEL_SIDECAR", yaml);
        Assert.Contains("OTEL_EXPORTER_OTLP_ENDPOINT", yaml);
    }

    /// <summary>The lines of one resource.</summary>
    private static string Resource(string yaml, string id)
    {
        var lines = yaml.Split('\n').SkipWhile(l => l.TrimEnd() != $"  {id}:").ToList();
        Assert.NotEmpty(lines);
        return string.Join('\n', lines.Take(1).Concat(lines.Skip(1).TakeWhile(l => l.StartsWith("   ", StringComparison.Ordinal))));
    }

    private static int Count(string yaml, string text) => yaml.Split(text).Length - 1;

    private static void AddSetting(PulumiAppServiceInfrastructure infra, string name, string value) =>
        ((List<object?>)infra.GetWebApp("api").Get("siteConfig.appSettings")!).Add(new Dictionary<string, object?> { ["name"] = name, ["value"] = value });

    [Fact]
    public async Task What_a_callback_sets_on_the_site_reaches_the_container()
    {
        var yaml = await ConfiguredAsync(infra =>
        {
            infra.GetWebApp("api")
                .Set("siteConfig.appCommandLine", "nginx -g 'daemon off;'")
                .Set("siteConfig.linuxFxVersion", "DOCKER|other.example.com/api:2")
                .Set("siteConfig.acrUseManagedIdentityCreds", true)
                .Set("siteConfig.acrUserManagedIdentityID", "my-client-id");
            AddSetting(infra, "WEBSITES_PORT", "9000");
        });

        var container = Resource(yaml, "apiSiteContainer");
        Assert.Contains("startUpCommand: \"nginx -g 'daemon off;'\"", container);
        Assert.Contains("image: \"other.example.com/api:2\"", container);
        Assert.Contains("targetPort: \"9000\"", container);
        Assert.Contains("authType: \"UserAssigned\"", container);
        Assert.Contains("userManagedIdentityClientId: \"my-client-id\"", container);
        Assert.Contains("SITECONTAINERS", yaml);
        Assert.Equal(1, Count(yaml, "\"WEBSITES_PORT\"") - Count(Resource(yaml, "envDashboard"), "\"WEBSITES_PORT\""));
    }

    [Fact]
    public async Task What_a_callback_sets_on_the_container_wins()
    {
        var yaml = await ConfiguredAsync(infra =>
        {
            infra.GetWebApp("api").Set("siteConfig.appCommandLine", "from-site");
            infra.GetSiteContainer("api").Set("startUpCommand", "from-container");
        });

        Assert.Contains("startUpCommand: \"from-container\"", yaml);
    }

    [Theory]
    [InlineData("public", true)]
    [InlineData("usgovernment", false)]
    [InlineData("china", false)]
    public async Task Only_the_public_cloud_gets_the_sidecar(string cloud, bool sidecar)
    {
        var yaml = await ConfiguredAsync(_ => { }, cloud: cloud);

        if (sidecar) Assert.Contains("SITECONTAINERS", yaml);
        else AssertClassic(yaml);
    }

    [Fact]
    public async Task An_App_Service_Environment_gets_no_sidecar() =>
        AssertClassic(await ConfiguredAsync(infra => infra.GetAppServicePlan().Set("hostingEnvironmentProfile", new Dictionary<string, object?> { ["id"] = "ase" })));

    [Theory]
    [InlineData("DOCKER_REGISTRY_SERVER_URL")]
    [InlineData("DOCKER_REGISTRY_SERVER_USERNAME")]
    [InlineData("DOCKER_REGISTRY_SERVER_PASSWORD")]
    public async Task Registry_settings_from_a_callback_keep_the_site_classic(string name) =>
        AssertClassic(await ConfiguredAsync(infra => AddSetting(infra, name, "value")));

    [Fact]
    public async Task Registry_settings_in_a_resource_of_their_own_keep_the_site_classic() =>
        AssertClassic(await ConfiguredAsync(infra => infra.AddResource("apiSettings", "azure-native:web:WebAppApplicationSettings")
            .Set("name", infra.GetWebApp("api").Ref("name")).Set("resourceGroupName", "rg")
            .Set("properties", new Dictionary<string, object?> { ["DOCKER_REGISTRY_SERVER_URL"] = "https://registry.example.com" })));

    [Fact]
    public async Task A_main_site_container_of_the_apps_own_is_not_doubled()
    {
        var yaml = await ConfiguredAsync(infra =>
        {
            infra.GetWebApp("api").Set("siteConfig.linuxFxVersion", "sitecontainers");
            infra.AddResource("mine", "azure-native:web:WebAppSiteContainer")
                .Set("name", infra.GetWebApp("api").Ref("name")).Set("resourceGroupName", "rg").Set("image", "nginx").Set("isMain", true);
        });

        Assert.Equal(1, Count(yaml, "azure-native:web:WebAppSiteContainer"));
        Assert.Contains("linuxFxVersion: \"sitecontainers\"", yaml);
    }

    [Fact]
    public async Task A_slot_that_shares_the_sites_configuration_stays_classic()
    {
        var yaml = await ConfiguredAsync(infra => infra.AddOutput("slotConfig", infra.GetWebApp("api").Get("siteConfig")));

        Assert.Equal(1, Count(yaml, "DOCKER|docker.io/library/nginx:1.29"));
        Assert.Equal(1, Count(yaml, "SITECONTAINERS"));
    }

    [Fact]
    public async Task A_removed_site_takes_its_container_and_role_with_it()
    {
        var yaml = await ConfiguredAsync(infra => infra.Program.Resources.Remove("apiSite"));

        Assert.DoesNotContain("apiSite", yaml);
    }

    [Fact]
    public async Task Roles_wait_for_every_app()
    {
        var yaml = await YamlAsync(builder =>
        {
            Api(builder);
            builder.AddContainer("web", "docker.io/library/nginx", "1.29").WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints();
            builder.AddContainer("private", "registry.example.com/private", "1").WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints()
                .WithEnvironment("DOCKER_REGISTRY_SERVER_URL", "https://registry.example.com");
        });

        foreach (var app in new[] { "api", "web", "private" })
        {
            var role = Resource(yaml, $"{app}SiteDashboardContributor");
            foreach (var dependency in new[] { "apiSiteContainer", "webSiteContainer", "privateSite" })
                Assert.Contains($"${{{dependency}}}", role);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_apps_own_settings_win_and_no_name_is_there_twice(bool dashboard)
    {
        string[] names = ["WEBSITES_PORT", "AZURE_CLIENT_ID", "OTEL_SERVICE_NAME", "OTEL_EXPORTER_OTLP_ENDPOINT", "OTEL_COLLECTOR_URL", "OTEL_CLIENT_ID", "ASPIRE_ENVIRONMENT_NAME"];
        var yaml = await ConfiguredAsync(_ => { }, api =>
        {
            foreach (var name in names) api.WithEnvironment(name, name == "WEBSITES_PORT" ? "9000" : "mine");
        }, dashboard);

        var site = Resource(yaml, "apiSite");
        foreach (var name in names) Assert.Equal(1, Count(site, $"\"{name}\""));
        Assert.Equal(names.Length - 1, Count(site, "\"mine\""));
        Assert.DoesNotContain("OTEL_EXPORTER_OTLP_PROTOCOL", site);
        if (dashboard) Assert.Contains("targetPort: \"9000\"", Resource(yaml, "apiSiteContainer"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    public async Task App_Service_storage_is_left_as_the_app_has_it(string? value)
    {
        var yaml = await ConfiguredAsync(_ => { }, api => { if (value is not null) api.WithEnvironment("WEBSITES_ENABLE_APP_SERVICE_STORAGE", value); });

        Assert.Equal(value is null ? 0 : 1, Count(yaml, "WEBSITES_ENABLE_APP_SERVICE_STORAGE"));
    }
}
