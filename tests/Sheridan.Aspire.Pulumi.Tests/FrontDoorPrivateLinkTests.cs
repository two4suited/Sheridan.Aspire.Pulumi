using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.FrontDoor;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public sealed class FrontDoorPrivateLinkTests
{
    [Fact]
    public void App_service_environment_gets_one_private_link_annotation_per_front_door()
    {
        var builder = DistributedApplication.CreateBuilder();
        var env = builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env"));
        var fd = builder.AddPulumiFrontDoor("fd", builder.Rg("fd"));

        env.WithAzureFrontDoorPrivateLink(fd).WithAzureFrontDoorPrivateLink(fd);

        var annotation = Assert.Single(env.Resource.Annotations.OfType<PulumiPrivateLinkTargetAnnotation>());
        Assert.Same(fd.Resource, annotation.Source);
    }

    [Theory]
    [InlineData(null, "${location}")]
    [InlineData("westeurope", "westeurope")]
    public async Task Container_apps_private_link_is_in_the_environments_region(string? region, string expected)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            var env = builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env"));
            if (region is not null) env.WithLocation(region);
            var fd = builder.AddPulumiFrontDoor("fd", builder.Rg("fd")).WithLocation("eastus2");
            env.WithAzureFrontDoorPrivateLink(fd);
            fd.WithOrigin(builder.AddContainer("api", "nginx").WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints());
        });

        Assert.Contains($"privateLinkLocation: {expected}", yaml.Replace("\"", ""));
    }
}
