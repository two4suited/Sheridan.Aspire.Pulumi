using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure;
using Sheridan.Aspire.Pulumi.Azure.AppService;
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
}
