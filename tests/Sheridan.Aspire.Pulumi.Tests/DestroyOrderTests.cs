using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Search;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class DestroyOrderTests
{
    private static async Task<IReadOnlyList<PipelineStep>> StepsAsync(string step, Action<IDistributedApplicationBuilder>? model = null)
    {
        var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
        {
            Args = ["--operation", "publish", "--step", "diagnostics"], DisableDashboard = true,
        });
        if (model is null)
        {
            var network = builder.AddPulumiStack("net", "dev");
            builder.AddPulumiStack("app", "dev").DependsOnStack(network);
        }
        else model(builder);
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
    public async Task A_chain_of_stacks_is_destroyed_from_its_end()
    {
        var steps = await StepsAsync(WellKnownPipelineSteps.Destroy, builder =>
        {
            var network = builder.AddPulumiStack("net", "dev");
            var data = builder.AddPulumiStack("data", "dev").DependsOnStack(network);
            builder.AddPulumiStack("app", "dev").DependsOnStack(data);
        });

        Assert.Contains("pulumi-destroy-data", steps.Single(s => s.Name == "pulumi-destroy-net").DependsOnSteps);
        Assert.Contains("pulumi-destroy-app", steps.Single(s => s.Name == "pulumi-destroy-data").DependsOnSteps);
    }

    [Fact]
    public async Task An_order_that_comes_from_references_is_reversed_too()
    {
        var steps = await StepsAsync(WellKnownPipelineSteps.Destroy, builder =>
        {
            var network = builder.AddPulumiStack("net", "dev");
            var apps = builder.AddPulumiStack("app", "dev");
            var first = builder.AddPulumiAzureSearch("first", builder.Rg("first")).WithPulumiStack(network);
            var environment = builder.AddPulumiAzureContainerAppEnvironment("aca", builder.Rg("aca")).WithPulumiStack(apps);
            builder.AddProject("api", TestProjects.Create("Destroy.Api.csproj")).WithComputeEnvironment(environment).WaitFor(first);
        });

        Assert.Contains("pulumi-destroy-app", steps.Single(s => s.Name == "pulumi-destroy-net").DependsOnSteps);
    }

    [PulumiCliFact]
    public async Task Only_a_stack_the_backend_does_not_have_counts_as_nothing_to_destroy()
    {
        var dir = Directory.CreateTempSubdirectory("pulumi-select-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "Pulumi.yaml"), "name: select-test\nruntime: yaml\n");
            var env = new Dictionary<string, string> { ["PULUMI_BACKEND_URL"] = new Uri(dir).AbsoluteUri, ["PULUMI_CONFIG_PASSPHRASE"] = "test" };

            Assert.False(await PulumiCli.TrySelectStackAsync(dir, "dev", NullLogger.Instance, default, env));
            await PulumiCli.RunOrThrowAsync(dir, ["stack", "init", "dev"], NullLogger.Instance, default, env: env);
            Assert.True(await PulumiCli.TrySelectStackAsync(dir, "dev", NullLogger.Instance, default, env));

            env["PULUMI_BACKEND_URL"] = "nothing://here";
            await Assert.ThrowsAsync<InvalidOperationException>(() => PulumiCli.TrySelectStackAsync(dir, "dev", NullLogger.Instance, default, env));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // Neither stack was ever created, so this whole destroy has nothing to run 'pulumi destroy' on.
    [PulumiCliFact]
    public async Task Stacks_that_were_never_created_do_not_fail_a_destroy()
    {
        var dir = Directory.CreateTempSubdirectory("pulumi-never-").FullName;
        try
        {
            var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
            {
                Args = ["--operation", "publish", "--step", "destroy", "--yes", "true", "--output-path", Path.Combine(dir, "out")],
                DisableDashboard = true,
            });
            var network = builder.AddPulumiStack("net", "dev").WithLocalBackend(Path.Combine(dir, "net"));
            builder.AddPulumiStack("app", "dev").WithLocalBackend(Path.Combine(dir, "app")).DependsOnStack(network);
            using var app = builder.Build();

            await app.RunAsync();

            Assert.True(Directory.Exists(Path.Combine(dir, "app")));
            Assert.Empty(Directory.EnumerateFiles(dir, "dev.json", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Destroying_one_stack_by_its_step_leaves_the_others()
    {
        var steps = await StepsAsync("pulumi-destroy-net");

        Assert.DoesNotContain("pulumi-destroy-app", steps.Single(s => s.Name == "pulumi-destroy-net").DependsOnSteps);
    }
}
