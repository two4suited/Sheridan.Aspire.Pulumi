using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Sheridan.Aspire.Pulumi.Azure.Sandboxes;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public sealed class ComputeEnvironmentRunModeTests
{
    // Aspire refuses to start with more than one compute environment in the model and a resource bound to none,
    // which under `aspire run` includes its own dashboard.
    [Fact]
    public void Compute_environments_are_not_in_the_model_under_aspire_run()
    {
        var builder = DistributedApplication.CreateBuilder();
        builder.AddPulumiAzureContainerAppEnvironment("aca", builder.Rg("aca"));
        builder.AddPulumiAzureAppServiceEnvironment("appsvc", builder.Rg("appsvc"));
        builder.AddPulumiAzureKubernetesEnvironment("aks", builder.Rg("aks"));

        builder.AddPulumiSandboxGroup("sandboxes", builder.Rg("sandboxes"));

        Assert.True(builder.ExecutionContext.IsRunMode);
        Assert.Empty(builder.Resources.OfType<IComputeEnvironmentResource>());
    }
}
