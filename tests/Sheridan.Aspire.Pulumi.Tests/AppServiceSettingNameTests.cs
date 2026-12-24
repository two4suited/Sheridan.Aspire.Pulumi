using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class AppServiceSettingNameTests
{
    [Fact]
    public async Task An_aspire_client_setting_too_long_for_app_service_is_left_out()
    {
        var fits = "Aspire__" + new string('a', 92);
        var tooLong = "Aspire__" + new string('b', 93);
        var own = new string('C', 101);

        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("app", "dev");
            builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env")).WithDashboard(false);
            builder.AddContainer("api", "nginx").WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints()
                .WithEnvironment(fits, "1").WithEnvironment(tooLong, "2").WithEnvironment(own, "3");
        });

        Assert.Contains(fits, yaml);
        Assert.DoesNotContain(tooLong, yaml);
        // The app's own setting is not dropped behind its back: Azure says what is wrong with it.
        Assert.Contains(own, yaml);
    }
}
