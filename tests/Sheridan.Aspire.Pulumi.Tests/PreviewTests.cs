using System.Text;
using Aspire.Hosting;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.Logging;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public sealed class PreviewStepTests
{
    [Fact]
    public void The_preview_step_is_not_part_of_a_deployment()
    {
        var builder = DistributedApplication.CreateBuilder();
        var stack = builder.AddPulumiStack("infra", "dev").Resource;
        var publish = new PipelineStep { Name = "pulumi-publish-infra", Action = _ => Task.CompletedTask };

        var preview = PulumiPreview.CreateStep(stack, publish);

        Assert.Equal("pulumi-preview-infra", preview.Name);
        Assert.Equal(["pulumi-publish-infra"], preview.DependsOnSteps);
        Assert.Empty(preview.RequiredBySteps);
        Assert.Empty(preview.Tags);
    }
}

public sealed partial class PulumiPipelineTests
{
    private Dictionary<string, string> StateFiles() => Directory.GetFiles(State, "*", SearchOption.AllDirectories)
        .ToDictionary(f => f, f => Convert.ToBase64String(File.ReadAllBytes(f)));

    private sealed class Collected : ILogger
    {
        private readonly StringBuilder _text = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_text) _text.AppendLine($"{logLevel}: {formatter(state, exception)}");
        }
        public override string ToString() { lock (_text) return _text.ToString(); }
    }

    // As the step does after it has generated the project, to read what 'pulumi preview' printed.
    private async Task<(string Output, string? Skipped)> PreviewAsync(string output, string? provider = null)
    {
        var dir = await RunAsync("pulumi-publish-app", output, provider);
        var builder = DistributedApplication.CreateBuilder();
        var stack = builder.AddPulumiStack("app", "dev").WithLocalBackend(State).WithConfig("app:token", "s3cr3t-value", secret: true);
        if (provider is not null) stack.WithSecretsProvider(provider);
        var log = new Collected();
        var skipped = await PulumiPreview.PreviewAsync(dir, stack.Resource, log, default);
        return (log.ToString(), skipped);
    }

    [PulumiCliFact]
    public async Task A_preview_before_the_first_deployment_creates_no_stack_or_backend()
    {
        await RunAsync("pulumi-preview-app");
        var (output, skipped) = await PreviewAsync("first");

        Assert.Null(skipped);
        Assert.Contains("pulumi:pulumi:Stack", output);
        Assert.Contains("create", output);
        Assert.Contains("has no stack 'dev' yet", output);
        Assert.DoesNotContain("s3cr3t-value", output);
        Assert.False(Directory.Exists(State));

        Directory.CreateDirectory(State); // a backend without the stack
        await RunAsync("pulumi-preview-app");
        Assert.Empty(Directory.GetFiles(State, "dev.json", SearchOption.AllDirectories));
    }

    [PulumiCliFact]
    public async Task A_preview_of_a_deployed_stack_shows_the_change_and_leaves_the_state_alone()
    {
        await RunAsync("deploy");
        var before = StateFiles();

        await RunAsync("pulumi-preview-app", "second");
        var (output, _) = await PreviewAsync("second");

        Assert.Contains("second", output);
        Assert.DoesNotContain("has no stack", output);
        Assert.DoesNotContain("s3cr3t-value", output);
        Assert.Equal(before, StateFiles());
    }

    [PulumiCliFact]
    public async Task A_new_stack_that_reads_another_one_is_not_previewed()
    {
        var dir = await RunAsync("pulumi-publish-app");
        var builder = DistributedApplication.CreateBuilder();
        var stack = builder.AddPulumiStack("app", "dev").WithLocalBackend(State).Resource;
        stack.Program = new PulumiProgram();
        stack.Program.Resources["stackRefNet"] = new Dictionary<string, object?> { ["type"] = "pulumi:pulumi:StackReference" };

        var skipped = await PulumiPreview.PreviewAsync(dir, stack, new Collected(), default);

        Assert.Contains("reads another stack", skipped);
        Assert.False(Directory.Exists(State));
    }

    [PulumiCliFact]
    public async Task A_preview_with_a_key_provider_leaves_the_state_alone()
    {
        await RunAsync("deploy", provider: "hashivault://pulumi");
        var before = StateFiles();

        var (output, _) = await PreviewAsync("third");

        Assert.Contains("third", output);
        Assert.Equal(before, StateFiles());
    }

    [PulumiCliFact]
    public async Task A_preview_says_that_a_superseded_resource_is_not_deleted()
    {
        await RunAsync("deploy");
        var dir = await RunAsync("pulumi-publish-app");
        var builder = DistributedApplication.CreateBuilder();
        var stack = builder.AddPulumiStack("app", "dev").WithLocalBackend(State).WithConfig("app:token", "s3cr3t-value", secret: true).Resource;
        stack.Program = new PulumiProgram();
        stack.Program.Supersede("pulumi:pulumi:Stack", "app-dev"); // the one resource this program has in state
        stack.Program.Supersede("azure-native:apimanagement:Policy", "absent");
        var log = new Collected();

        await PulumiPreview.PreviewAsync(dir, stack, log, default);

        Assert.Contains("shows 'app-dev' (pulumi:pulumi:Stack) as deleted, but a deployment only drops it", log.ToString());
        Assert.DoesNotContain("'absent'", log.ToString());
    }

    [Fact]
    public async Task Arguments_left_out_of_a_preview_are_a_warning()
    {
        var builder = DistributedApplication.CreateBuilder();
        var stack = builder.AddPulumiStack("app", "dev").Resource;
        stack.Previewing = true;
        var worker = builder.AddContainer("worker", "worker").WithArgs("--vault", "x");
        var log = new Collected();

        var arguments = await ComputeContainer.ArgumentsAsync(worker.Resource, builder.ExecutionContext, log, stack,
            (_, _) => throw new InvalidOperationException("no output yet"), default);

        Assert.Null(arguments);
        Assert.Contains("Warning: Deferring the command-line arguments of worker: no output yet", log.ToString());
    }

    [PulumiCliFact]
    public async Task A_missing_file_backend_under_home_is_created_and_previewed()
    {
        var name = $".pulumi-test-{Guid.NewGuid():N}";
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), name);
        var url = $"file://~/{name}";
        try
        {
            Assert.True(PulumiBackend.IsMissingFileBackend(url));
            var dir = await RunAsync("pulumi-publish-app");
            var stack = DistributedApplication.CreateBuilder().AddPulumiStack("app", "dev").WithLocalBackend(url).Resource;

            Assert.Null(await PulumiPreview.PreviewAsync(dir, stack, new Collected(), default));
            Assert.False(Directory.Exists(home));

            PulumiBackend.EnsureFileBackendDirectory(url);
            Assert.True(Directory.Exists(home));
        }
        finally
        {
            if (Directory.Exists(home)) Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public void Values_left_out_of_a_preview_are_warnings()
    {
        var builder = DistributedApplication.CreateBuilder();
        var stack = builder.AddPulumiStack("app", "dev").Resource;
        stack.Previewing = true;
        var log = new Collected();

        log.LogDeferredEnvironmentVariable(stack, "Endpoint", "api", new InvalidOperationException("no output yet"));

        Assert.Contains("Warning: Deferring environment variable Endpoint for api", log.ToString());
    }
}
