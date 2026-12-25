using Aspire.Hosting;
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
}
