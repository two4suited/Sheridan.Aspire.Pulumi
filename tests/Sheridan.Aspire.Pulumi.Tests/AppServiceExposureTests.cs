using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class AppServiceExposureTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void An_app_without_an_external_endpoint_is_public_without_asking(bool external, bool expected)
    {
        var builder = DistributedApplication.CreateBuilder();
        builder.AddPulumiStack("app", "dev");
        var env = builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env"));
        var api = builder.AddContainer("api", "nginx").WithHttpEndpoint(targetPort: 80);
        if (external) api.WithExternalHttpEndpoints();

        Assert.Equal(expected, env.Resource.IsPublicWithoutAsking(api.Resource));
    }

    [Fact]
    public void An_internal_endpoint_declared_before_the_external_one_is_the_published_one()
    {
        var builder = DistributedApplication.CreateBuilder();
        builder.AddPulumiStack("app", "dev");
        var env = builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env"));
        var api = builder.AddContainer("api", "nginx")
            .WithHttpEndpoint(targetPort: 9000, name: "admin")
            .WithHttpEndpoint(targetPort: 80, name: "web")
            .WithEndpoint("web", e => e.IsExternal = true);

        Assert.True(env.Resource.IsPublicWithoutAsking(api.Resource));
    }

    [Fact]
    public void An_app_without_endpoints_gets_no_warning()
    {
        var builder = DistributedApplication.CreateBuilder();
        builder.AddPulumiStack("app", "dev");
        var env = builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env"));
        var worker = builder.AddContainer("worker", "nginx");

        Assert.False(env.Resource.IsPublicWithoutAsking(worker.Resource));
    }
}
