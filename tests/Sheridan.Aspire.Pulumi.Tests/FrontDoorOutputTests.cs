#pragma warning disable ASPIREPROBES001
using System.Reflection;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.FrontDoor;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public sealed class FrontDoorOutputTests
{
    [Fact]
    public async Task Profile_id_is_output_and_referenced_by_IdOutputReference()
    {
        var builder = DistributedApplication.CreateBuilder();
        var fd = builder.AddPulumiFrontDoor("fd", builder.Rg("fd"));
        fd.WithPulumiStack(builder.AddPulumiStack("s", "dev"));

        var program = await ContributeAsync(fd.Resource);

        Assert.Equal("${fd.id}", program.Outputs["fdId"]);
        Assert.Equal("{s.outputs.fdId}", fd.Resource.IdOutputReference.ValueExpression);
    }

    [Fact]
    public async Task Profile_id_is_available_before_the_origin_apps_exist()
    {
        var builder = DistributedApplication.CreateBuilder();
        var env = builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env"));
        var api = builder.AddContainer("api", "img").WithHttpEndpoint().WithExternalHttpEndpoints().WithComputeEnvironment(env);
        var fd = builder.AddPulumiFrontDoor("fd", builder.Rg("fd")).WithOrigin(api);
        fd.WithPulumiStack(builder.AddPulumiStack("s", "dev"));

        var program = await ContributeAsync(fd.Resource);
        program.AddAppResource("apiApp", new() { ["type"] = "azure-native:app:ContainerApp" });
        var provision = program.PlanProvision("s", "test", new HashSet<string>()).ProvisionYaml;   // first deploy

        // The provision pass leaves out the origin (it reads the app) but keeps the id, so the app can consume it.
        Assert.NotNull(provision);
        Assert.Contains("fdapiOrigin", program.GetDeferredResources());
        Assert.DoesNotContain("fdapiOrigin:", provision);
        Assert.Contains("fdId:", provision);
        // Targeted, so the output is recorded with a value rather than null.
        Assert.Contains(("azure-native:cdn:Profile", "fd"), program.GetInfrastructureTargets());
    }

    [Fact]
    public async Task Health_probe_of_an_http_endpoint_is_a_GET_over_https()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            var env = builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env"));
            var api = builder.AddContainer("api", "nginx").WithHttpEndpoint(targetPort: 80).WithExternalHttpEndpoints()
                .WithHttpProbe(ProbeType.Readiness, "/ready").WithComputeEnvironment(env);
            builder.AddPulumiFrontDoor("fd", builder.Rg("fd")).WithOrigin(api);
        });

        Assert.Contains("probePath: /ready", yaml.Replace("\"", ""));
        Assert.Contains("probeProtocol: Https", yaml.Replace("\"", ""));
        Assert.Contains("probeRequestType: GET", yaml.Replace("\"", ""));
    }

    [Fact]
    public void IdOutputReference_requires_a_bound_stack()
    {
        var app = DistributedApplication.CreateBuilder();
        var fd = app.AddPulumiFrontDoor("fd", app.Rg("fd"));

        Assert.Throws<PulumiStackNotBoundException>(() => fd.Resource.IdOutputReference.Stack);
    }

    private static async Task<PulumiProgram> ContributeAsync(AzureFrontDoorResource frontDoor)
    {
        var program = new PulumiProgram();
        var contribute = typeof(AzureFrontDoorResource).GetMethod("ContributeResourcesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)contribute.Invoke(frontDoor, [program, null, "rg", "westus"])!;
        return program;
    }
}
