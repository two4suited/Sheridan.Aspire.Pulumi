using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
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

    [Fact]
    public async Task A_referenced_app_with_a_hyphen_in_its_name_fails_the_publish()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("app", "dev");
            builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env"));
            var api = builder.AddContainer("api-service", "nginx").WithHttpEndpoint(targetPort: 80);
            builder.AddContainer("web", "nginx").WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints()
                .WithReference(api.GetEndpoint("http"));
        }));

        Assert.Contains("web has services__api-service__http__0", error.ToString());
    }

    [Fact]
    public async Task A_connection_name_with_a_hyphen_is_set_under_its_portable_name()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("app", "dev");
            builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env"));
            var db = builder.AddConnectionString("my-db", ReferenceExpression.Create($"Server=example"));
            var other = builder.AddConnectionString("cache", ReferenceExpression.Create($"Server=example"));
            builder.AddContainer("web", "nginx").WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints()
                .WithReference(db).WithReference(other, connectionName: "my__cache");
        });

        Assert.Contains("ConnectionStrings__my_db", yaml);
        Assert.DoesNotContain("ConnectionStrings__my-db", yaml);
        // A name without a hyphen keeps the setting it always had.
        Assert.Contains("ConnectionStrings__my__cache", yaml);
    }
}
