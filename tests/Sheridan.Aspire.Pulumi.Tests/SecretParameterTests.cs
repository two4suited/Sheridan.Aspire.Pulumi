using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Secret parameters used as environment variables never reach the generated files as plain text.</summary>
public sealed class SecretParameterTests
{
    private const string Secret = "s3cr3t-Value-42";
    private const string ShortSecret = "p@5s";
    private static readonly string ApiPath = TestProjects.Create("Api.csproj");

    public enum Target { ContainerApps, AppService, Kubernetes }

    public enum Shape { Direct, Composed, ShortComposed, UriFormatted, ConnectionString, ReadByCallback }

    public static TheoryData<Target, Shape> Cases()
    {
        var data = new TheoryData<Target, Shape>();
        foreach (var target in Enum.GetValues<Target>())
            foreach (var shape in Enum.GetValues<Shape>())
                data.Add(target, shape);
        return data;
    }

    private static async Task<(string Yaml, Exception? Error)> PublishAsync(Action<IDistributedApplicationBuilder> model)
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
            {
                Args = ["--operation", "publish", "--step", "publish", "--output-path", dir],
            });
            builder.Configuration["Parameters:key"] = Secret;
            builder.Configuration["Parameters:pin"] = ShortSecret;
            builder.Configuration["Parameters:plain"] = "visible-setting";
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

    private static void AddEnvironment(IDistributedApplicationBuilder builder, Target target)
    {
        builder.AddPulumiStack("app", "dev");
        _ = target switch
        {
            Target.ContainerApps => (IResourceBuilder<IResource>)builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env")),
            Target.AppService => builder.AddPulumiAzureAppServiceEnvironment("env", builder.Rg("env")),
            _ => builder.AddPulumiAzureKubernetesEnvironment("env", builder.Rg("env")),
        };
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Secret_parameters_are_passed_as_secret_config(Target target, Shape shape)
    {
        var (yaml, error) = await PublishAsync(builder =>
        {
            AddEnvironment(builder, target);
            var key = builder.AddParameter("key", secret: true);
            var pin = builder.AddParameter("pin", secret: true);
            var api = builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint();
            _ = shape switch
            {
                Shape.Direct => api.WithEnvironment("VALUE", key),
                Shape.Composed => api.WithEnvironment("VALUE", ReferenceExpression.Create($"user=a;password={key}")),
                Shape.ShortComposed => api.WithEnvironment("VALUE", ReferenceExpression.Create($"user=a;password={pin}")),
                Shape.UriFormatted => api.WithEnvironment("VALUE", ReferenceExpression.Create($"amqp://a:{pin:uri}@host")),
                Shape.ConnectionString => api.WithReference(builder.AddConnectionString("db", ReferenceExpression.Create($"Password={key}"))),
                _ => api.WithEnvironment(async c => c.EnvironmentVariables["VALUE"] = "Bearer " + await key.Resource.GetValueAsync(default)),
            };
        });

        Assert.True(error is null, error?.ToString());
        Assert.DoesNotContain(Secret, yaml);
        Assert.DoesNotContain(ShortSecret, yaml);
        Assert.DoesNotContain("p%405s", yaml);
        Assert.Contains("${aspireSecret", yaml);
        if (target == Target.ContainerApps) Assert.Contains("secretRef:", yaml);
        if (target == Target.Kubernetes) Assert.Contains("kubernetes:core/v1:Secret", yaml);
    }

    [Theory]
    [InlineData(Target.ContainerApps)]
    [InlineData(Target.AppService)]
    [InlineData(Target.Kubernetes)]
    public async Task Other_parameters_stay_plain(Target target)
    {
        var (yaml, error) = await PublishAsync(builder =>
        {
            AddEnvironment(builder, target);
            builder.AddParameter("key", secret: true); // in the model, but unused
            builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint().WithEnvironment("VALUE", builder.AddParameter("plain"));
        });

        Assert.True(error is null, error?.ToString());
        Assert.Contains("\"visible-setting\"", yaml);
        Assert.DoesNotContain("aspireSecret", yaml);
    }

    [Fact]
    public async Task A_secret_composed_with_a_container_app_endpoint_keeps_the_endpoint_interpolated()
    {
        var (yaml, error) = await PublishAsync(builder =>
        {
            AddEnvironment(builder, Target.ContainerApps);
            var key = builder.AddParameter("key", secret: true);
            var backend = builder.AddDotnetProject("backend", ApiPath).WithHttpEndpoint();
            builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint()
                .WithEnvironment("VALUE", ReferenceExpression.Create($"{backend.GetEndpoint("http")}?code={key}"));
        });

        Assert.True(error is null, error?.ToString());
        Assert.DoesNotContain(Secret, yaml);
        Assert.Matches(@"value: ""https://backend\.internal\.\$\{env[A-Za-z]*\.defaultDomain\}\?code=\$\{aspireSecret\w+\}""", yaml);
        Assert.Contains("secretRef: \"value\"", yaml);
    }

    [Theory]
    [InlineData(false)] // only the written value is secret
    [InlineData(true)] // alongside one composed from its parameter
    public async Task A_secret_written_as_text_beside_an_endpoint_is_replaced_too(bool alsoComposed)
    {
        var (yaml, error) = await PublishAsync(builder =>
        {
            AddEnvironment(builder, Target.ContainerApps);
            var key = builder.AddParameter("key", secret: true);
            var pin = builder.AddParameter("pin", secret: true);
            var backend = builder.AddDotnetProject("backend", ApiPath).WithHttpEndpoint();
            var endpoint = backend.GetEndpoint("http");
            builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint().WithEnvironment(async c =>
            {
                var text = await key.Resource.GetValueAsync(c.CancellationToken);
                c.EnvironmentVariables["VALUE"] = alsoComposed
                    ? ReferenceExpression.Create($"{endpoint}?pin={pin}&code={text!}")
                    : ReferenceExpression.Create($"{endpoint}?code={text!}");
            });
        });

        Assert.True(error is null, error?.ToString());
        Assert.DoesNotContain(Secret, yaml);
        Assert.DoesNotContain(ShortSecret, yaml);
        Assert.Matches(@"\.defaultDomain\}\?(pin=\$\{aspireSecret\w+\}&)?code=\$\{aspireSecret\w+\}""", yaml);
    }

    [Fact]
    public async Task An_unchosen_secret_branch_does_not_break_an_endpoint_value()
    {
        var (yaml, error) = await PublishAsync(builder =>
        {
            AddEnvironment(builder, Target.ContainerApps);
            var key = builder.AddParameter("key", secret: true);
            var mode = builder.AddParameter("plain");
            var backend = builder.AddDotnetProject("backend", ApiPath).WithHttpEndpoint();
            builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint().WithEnvironment("VALUE", ReferenceExpression.CreateConditional(
                mode.Resource, "other", ReferenceExpression.Create($"{key}"), ReferenceExpression.Create($"{backend.GetEndpoint("http")}/open")));
        });

        Assert.True(error is null, error?.ToString());
        Assert.DoesNotContain(Secret, yaml);
        Assert.Matches(@"\.defaultDomain\}/open""", yaml);
    }
}
