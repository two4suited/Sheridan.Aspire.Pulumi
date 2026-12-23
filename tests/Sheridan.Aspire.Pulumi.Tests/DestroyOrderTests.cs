using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class DestroyOrderTests
{
    private static async Task<IReadOnlyList<PipelineStep>> StepsAsync(string step)
    {
        var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
        {
            Args = ["--operation", "publish", "--step", "diagnostics"], DisableDashboard = true,
        });
        var network = builder.AddPulumiStack("net", "dev");
        var apps = builder.AddPulumiStack("app", "dev").DependsOnStack(network);
        // Configurations see the step that was asked for, so name it without running a destroy.
        builder.Services.Configure<PipelineOptions>(o => o.Step = step);
        IReadOnlyList<PipelineStep> steps = [];
        builder.Pipeline.AddPipelineConfiguration(context => { steps = context.Steps; return Task.CompletedTask; });
        // Both destroy steps come after this one, so that no test ever runs 'pulumi destroy'.
        builder.Pipeline.AddStep("stop", _ => throw new InvalidOperationException("stopped before destroying"),
            requiredBy: WellKnownPipelineSteps.DestroyPrereq);
        using var app = builder.Build();
        var error = await Assert.ThrowsAnyAsync<Exception>(() => app.RunAsync());
        Assert.Contains("stopped before destroying", error.ToString());
        return steps;
    }

    [Fact]
    public async Task A_destroy_takes_the_dependent_stack_first()
    {
        var steps = await StepsAsync(WellKnownPipelineSteps.Destroy);

        Assert.Contains("pulumi-destroy-app", steps.Single(s => s.Name == "pulumi-destroy-net").DependsOnSteps);
        Assert.DoesNotContain("pulumi-destroy-net", steps.Single(s => s.Name == "pulumi-destroy-app").DependsOnSteps);
    }

    [Fact]
    public async Task Destroying_one_stack_by_its_step_leaves_the_others()
    {
        var steps = await StepsAsync("pulumi-destroy-net");

        Assert.DoesNotContain("pulumi-destroy-app", steps.Single(s => s.Name == "pulumi-destroy-net").DependsOnSteps);
    }
}
