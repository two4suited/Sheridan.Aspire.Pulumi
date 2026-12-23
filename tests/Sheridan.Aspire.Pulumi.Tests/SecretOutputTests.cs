using System.Diagnostics;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.Logging.Abstractions;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Secret stack outputs resolve to their real value, and never reach the generated files as plain text.</summary>
public sealed class SecretOutputTests
{
    private const string Secret = "Host=h;Password=p@ss;w\"ord é€漢";
    private static readonly string ApiPath = TestProjects.Create("Api.csproj");

    /// <summary>Stands in for a <see cref="PulumiOutputReference"/> to a secret output.</summary>
    private sealed class SecretValue : IValueProvider, IManifestExpressionProvider
    {
        public string ValueExpression => "{stack.outputs.cs}";

        public ValueTask<string?> GetValueAsync(CancellationToken cancellationToken = default)
        {
            PulumiSecretScope.Record(Secret);
            return new(Secret);
        }
    }

    public enum Target { ContainerApps, AppService, Kubernetes }

    private static async Task<(string Yaml, Exception? Error)> PublishAsync(Action<IDistributedApplicationBuilder> model)
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
            {
                Args = ["--operation", "publish", "--step", "publish", "--output-path", dir],
            });
            model(builder);
            using var app = builder.Build();
            var error = await Record.ExceptionAsync(() => app.RunAsync());
            Assert.Empty(Directory.GetFiles(dir, "Pulumi.yaml", SearchOption.AllDirectories).SelectMany(f => SchemaCheck.Problems(File.ReadAllText(f))));
            return (string.Concat(Directory.GetFiles(dir, "Pulumi*.yaml", SearchOption.AllDirectories).Select(File.ReadAllText)), error);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(Target.ContainerApps, false)]
    [InlineData(Target.AppService, false)]
    [InlineData(Target.Kubernetes, false)]
    [InlineData(Target.ContainerApps, true)] // the environment callback reads the value itself
    [InlineData(Target.AppService, true)]
    [InlineData(Target.Kubernetes, true)]
    public async Task Secret_environment_values_are_passed_as_secret_config(Target target, bool readByCallback)
    {
        var (yaml, error) = await PublishAsync(builder =>
        {
            builder.AddPulumiStack("app", "dev");
            _ = target switch
            {
                Target.ContainerApps => (IResourceBuilder<IResource>)builder.AddPulumiAzureContainerAppEnvironment("env"),
                Target.AppService => builder.AddPulumiAzureAppServiceEnvironment("env"),
                _ => builder.AddPulumiAzureKubernetesEnvironment("env"),
            };
            var secret = new SecretValue();
            var api = builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint();
            if (readByCallback)
                api.WithEnvironment(async c => c.EnvironmentVariables["DB"] = (await secret.GetValueAsync())!);
            else
                api.WithEnvironment(c => c.EnvironmentVariables["DB"] = ReferenceExpression.Create($"{secret};Database=x"));
        });

        Assert.True(error is null, error?.ToString());
        Assert.DoesNotContain("Password=", yaml);
        Assert.Contains("${aspireSecret", yaml);
        if (target == Target.ContainerApps) Assert.Contains("secretRef: \"db\"", yaml);
        if (target == Target.Kubernetes) Assert.Contains("kubernetes:core/v1:Secret", yaml);
    }

    private sealed class Leak(string name) : Resource(name), IPulumiProgramContributor
    {
        public PulumiStackResource? Stack => null;

        public async Task ContributeAsync(PulumiProgram program, PipelineStepContext context) =>
            program.Outputs["leak"] = "x-" + await new SecretValue().GetValueAsync(context.CancellationToken);
    }

    [Fact]
    public async Task A_program_holding_a_secret_as_plain_text_is_not_written()
    {
        var (yaml, error) = await PublishAsync(builder =>
        {
            builder.AddPulumiStack("app", "dev");
            builder.AddResource(new Leak("leak"));
        });

        Assert.NotNull(error);
        Assert.DoesNotContain("Password=", yaml);
        Assert.DoesNotContain("Password=", error.ToString());
    }

    [Fact]
    public void Secret_values_get_their_own_config_keys()
    {
        var program = new PulumiProgram();

        Assert.Equal("${aspireSecretappAB}", program.AddSecretValue("app-A_B", "one"));
        Assert.Equal("${aspireSecretappAB}", program.AddSecretValue("appAB", "one"));
        Assert.Equal("${aspireSecretappAB2}", program.AddSecretValue("appAB", "two"));
        Assert.Equal(2, program.SecretValues.Count);
        Assert.DoesNotContain("two", program.ToYaml("p", "d"));
    }

    private sealed class Echo(string name) : Resource(name), IPulumiProgramContributor
    {
        public PulumiStackResource? Stack => null;

        public Task ContributeAsync(PulumiProgram program, PipelineStepContext context)
        {
            program.Outputs["plain"] = "hello";
            program.Outputs["echo"] = new Dictionary<string, object?> { ["fn::secret"] = program.AddSecretValue("echo", Secret) };
            program.Outputs["trailing"] = new Dictionary<string, object?>
            {
                ["fn::toBase64"] = program.AddSecretValue("trailing", "line1\nline2\n"),
            };
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_deploy_applies_secret_values_and_references_read_the_real_secret_output()
    {
        if (!PulumiOnPath()) return;

        // Inherited by the pipeline's pulumi calls.
        if (Environment.GetEnvironmentVariable("PULUMI_CONFIG_PASSPHRASE") is null)
            Environment.SetEnvironmentVariable("PULUMI_CONFIG_PASSPHRASE", "test");
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
            {
                Args = ["--operation", "publish", "--step", "pulumi-deploy-secrets", "--output-path", Path.Combine(root, "out")],
            });
            var stack = builder.AddPulumiStack("secrets", "dev").WithLocalBackend(Path.Combine(root, "state"));
            builder.AddResource(new Echo("echo"));
            using var app = builder.Build();
            await app.RunAsync();

            var files = Directory.GetFiles(root, "Pulumi*.yaml", SearchOption.AllDirectories);
            Assert.NotEmpty(files);
            Assert.All(files, f => Assert.DoesNotContain("Password=", File.ReadAllText(f)));

            using var scope = PulumiSecretScope.Begin();
            Assert.Equal("hello", await new PulumiOutputReference(stack.Resource, "plain").GetValueAsync());
            Assert.False(scope.ReadSecret);
            Assert.Equal(Secret, await new PulumiOutputReference(stack.Resource, "echo").GetValueAsync());
            Assert.True(scope.ReadSecret);
            // A trailing newline (e.g. of a PEM key) survives 'pulumi config set'.
            Assert.Equal("line1\nline2\n", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(
                (await new PulumiOutputReference(stack.Resource, "trailing").GetValueAsync())!)));
            await Assert.ThrowsAsync<PulumiOutputNotAvailableException>(async () =>
                await new PulumiOutputReference(stack.Resource, "nope").GetValueAsync());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static bool PulumiOnPath()
    {
        try { using var pr = Process.Start(new ProcessStartInfo("pulumi", "version") { RedirectStandardOutput = true, RedirectStandardError = true })!; pr.WaitForExit(); return pr.ExitCode == 0; }
        catch { return false; }
    }

    [Fact]
    public void A_secret_with_dollars_is_found_escaped()
    {
        using var scope = PulumiSecretScope.Begin();
        PulumiSecretScope.Record("pa$$word123");

        Assert.True(scope.IsWrittenTo("value: \"" + ComputeContainer.EscapeLiteral("pa$$word123") + "\""));
    }
}
