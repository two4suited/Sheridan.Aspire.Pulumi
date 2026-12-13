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
    private const string Secret = "sup3r-s3cret-v@lue";
    private const string Short = "p1n";
    private static readonly string ApiPath = TestProjects.Create("Api.csproj");

    public enum Target { ContainerApps, AppService, Kubernetes }

    public enum Use { Parameter, Expression, NestedExpression, ConnectionString, CallbackRead, ShortValue, ShortInExpression }

    public static TheoryData<Target, Use> Cases()
    {
        var data = new TheoryData<Target, Use>();
        foreach (var t in Enum.GetValues<Target>())
            foreach (var u in Enum.GetValues<Use>())
                data.Add(t, u);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Secret_parameters_are_passed_as_secret_config(Target target, Use use)
    {
        var secret = use is Use.ShortValue or Use.ShortInExpression ? Short : Secret;
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
            {
                Args = ["--operation", "publish", "--step", "publish", "--output-path", dir],
            });
            builder.Configuration["Parameters:pw"] = secret;
            builder.Configuration["Parameters:plain"] = "not-a-secret-value";
            builder.AddPulumiStack("app", "dev");
            _ = target switch
            {
                Target.ContainerApps => (IResourceBuilder<IResource>)builder.AddPulumiAzureContainerAppEnvironment("env"),
                Target.AppService => builder.AddPulumiAzureAppServiceEnvironment("env"),
                _ => builder.AddPulumiAzureKubernetesEnvironment("env"),
            };
            var pw = builder.AddParameter("pw", secret: true);
            var plain = builder.AddParameter("plain");
            var api = builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint().WithEnvironment("PLAIN", plain);
            switch (use)
            {
                case Use.Parameter or Use.ShortValue:
                    api.WithEnvironment("DB", pw);
                    break;
                case Use.Expression or Use.ShortInExpression:
                    api.WithEnvironment("DB", ReferenceExpression.Create($"Password={pw.Resource};Database=x"));
                    break;
                case Use.NestedExpression:
                    var inner = ReferenceExpression.Create($"{pw.Resource}");
                    api.WithEnvironment("DB", ReferenceExpression.Create($"a={inner}"));
                    break;
                case Use.ConnectionString:
                    var cs = builder.AddConnectionString("db", ReferenceExpression.Create($"Password={pw.Resource}"));
                    api.WithReference(cs);
                    break;
                case Use.CallbackRead:
                    api.WithEnvironment(async c => c.EnvironmentVariables["DB"] = "x-" + await pw.Resource.GetValueAsync(c.CancellationToken));
                    break;
            }

            using var app = builder.Build();
            await app.RunAsync();

            var yaml = string.Concat(Directory.GetFiles(dir, "Pulumi*.yaml", SearchOption.AllDirectories).Select(File.ReadAllText));
            Assert.Contains("not-a-secret-value", yaml);
            Assert.DoesNotContain(secret, yaml);
            Assert.Contains("${aspireSecret", yaml);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Secret_parameters_are_found_through_references_but_not_endpoints()
    {
        var builder = DistributedApplication.CreateBuilder();
        var pw = builder.AddParameter("pw", secret: true).Resource;
        var plain = builder.AddParameter("plain").Resource;
        var cs = builder.AddConnectionString("db", ReferenceExpression.Create($"Password={pw}"));
        var api = builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint().WithReference(cs);

        Assert.True(PulumiSecretScope.ReferencesSecretParameter(cs.Resource));
        Assert.True(PulumiSecretScope.ReferencesSecretParameter(ReferenceExpression.Create($"x={ReferenceExpression.Create($"{pw}")}")));
        Assert.False(PulumiSecretScope.ReferencesSecretParameter(ReferenceExpression.Create($"x={plain}")));
        Assert.False(PulumiSecretScope.ReferencesSecretParameter(api.GetEndpoint("http")));
        Assert.False(PulumiSecretScope.ReferencesSecretParameter("literal"));
    }
}
