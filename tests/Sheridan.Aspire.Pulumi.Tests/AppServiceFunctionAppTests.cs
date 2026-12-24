using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Functions;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class AppServiceFunctionAppTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_function_app_is_created_as_one(bool function)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("app", "dev");
            builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env")).WithDashboard(false);
            var api = builder.AddContainer("api", "nginx").WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints();
            if (function) api.WithAnnotation(new PulumiFunctionAppAnnotation());
        });

        Assert.Equal(function, yaml.Contains("functionapp,linux,container"));
        Assert.Equal(function, yaml.Contains("FUNCTIONS_EXTENSION_VERSION"));
        Assert.Equal(function, yaml.Contains("WEBSITES_ENABLE_APP_SERVICE_STORAGE"));
    }

    [Theory]
    [InlineData("<ContainerUser>root</ContainerUser>", false, true)]
    [InlineData("""<ContainerUser Condition="'$(Configuration)' == 'Release'">root</ContainerUser>""", false, true)]
    [InlineData("", false, false)]
    [InlineData("", true, true)]
    public async Task A_function_project_must_run_as_root_to_deploy(string property, bool dockerfile, bool passes)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var project = Path.Combine(directory.FullName, "Func.csproj");
            await File.WriteAllTextAsync(project, $"<Project><PropertyGroup>{property}</PropertyGroup></Project>");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "Dockerfile"), "FROM scratch");
            void Model(IDistributedApplicationBuilder builder)
            {
                builder.AddPulumiStack("app", "dev");
                builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env")).WithDashboard(false);
                var func = builder.AddPulumiAzureFunctionsProject("func", builder.Rg("env"), project).WithExternalHttpEndpoints();
                if (dockerfile) func.PublishAsDockerFile();
            }

            var (_, error) = await PublishRunner.PublishAsync(Model, "--step", "check-function-apps-env");
            if (passes) Assert.Null(error);
            else Assert.Contains("ContainerUser", error?.ToString());

            // Publish and destroy, which makes the program the same way, don't ask.
            var yaml = await PublishRunner.YamlAsync(Model);
            Assert.Contains("functionapp,linux,container", yaml);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task The_apps_own_settings_win()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("app", "dev");
            builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env")).WithDashboard(false);
            builder.AddContainer("api", "nginx").WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints()
                .WithAnnotation(new PulumiFunctionAppAnnotation()).WithEnvironment("FUNCTIONS_EXTENSION_VERSION", "~9");
        });

        Assert.Contains("~9", yaml);
        Assert.DoesNotContain("~4", yaml);
    }
}
