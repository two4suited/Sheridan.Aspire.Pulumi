using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.Pipelines;
#pragma warning disable ASPIREPIPELINES001
using Microsoft.Extensions.Logging;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Certificates of cert-manager gateways: the issuer annotation and the temporary secrets.</summary>
public sealed class KubernetesTlsTests
{
    private static readonly string ApiPath = TestProjects.Create("Tls.Api.csproj");

    [Theory]
    [InlineData("letsencrypt", "letsencrypt")]
    [InlineData("LetsEncrypt", "letsencrypt")]
    public async Task The_gateway_names_the_cluster_issuer_it_waits_for(string issuerName, string objectName)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            var aks = builder.AddPulumiKubernetes("aks", builder.Rg("aks"));
            var api = builder.AddProject("api", ApiPath).WithHttpEndpoint(targetPort: 8080).WithExternalHttpEndpoints();
            var issuer = aks.AddCertManager("cert-manager").AddIssuer(issuerName).WithLetsEncryptStaging("a@example.com").WithHttp01Solver();
            aks.AddGateway("web").WithGatewayClass("nginx").WithHostname("a.example.com").WithRoute("/", api.GetEndpoint("http")).WithTls(issuer);
        });
        var flat = string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains($"cert-manager.io/cluster-issuer: {objectName} ", flat);
        Assert.Contains($"metadata: name: {objectName} ", flat);
        Assert.Contains("parentRefs: - group: gateway.networking.k8s.io kind: Gateway name: web", flat); // the solver found the gateway
        Assert.Contains($"- ${{aks{objectName}ClusterIssuer}}", flat, StringComparison.OrdinalIgnoreCase); // and the gateway depends on the issuer
    }

    [Fact]
    public void The_temporary_secret_holds_a_self_signed_certificate()
    {
        using var manifest = JsonDocument.Parse(TlsPlaceholder.Manifest("web-tls", "default", "a.example.com"));
        var root = manifest.RootElement;
        string Pem(string key) => Encoding.ASCII.GetString(Convert.FromBase64String(root.GetProperty("data").GetProperty(key).GetString()!));

        Assert.Equal("kubernetes.io/tls", root.GetProperty("type").GetString());
        Assert.Equal("web-tls", root.GetProperty("metadata").GetProperty("name").GetString());
        using var certificate = X509Certificate2.CreateFromPem(Pem("tls.crt"), Pem("tls.key")); // throws unless the key is the certificate's
        Assert.Equal(["a.example.com"], certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single().EnumerateDnsNames());
    }

    [Theory]
    [InlineData(0, "", LogLevel.Information)]
    [InlineData(1, "Error from server (AlreadyExists): secrets \"web-tls\" already exists", LogLevel.Information)]
    [InlineData(1, "Error from server (Forbidden)", LogLevel.Warning)]
    public async Task A_temporary_secret_is_only_ever_created(int exit, string output, LogLevel level)
    {
        var calls = new List<string[]>();
        var logger = new ListLogger();
        await TlsPlaceholder.CreateMissingAsync(new Dictionary<string, string> { ["web-tls"] = "a.example.com" }, "default",
            (args, _) => { calls.Add(args); return Task.FromResult((exit, output)); }, logger, CancellationToken.None);

        Assert.Equal("create", Assert.Single(calls)[0]);
        Assert.Equal(level, Assert.Single(logger.Levels));
        Assert.False(File.Exists(calls[0][^1])); // the key doesn't stay on disk
    }

    [Fact]
    public async Task Without_kubectl_the_deployment_goes_on_with_a_warning()
    {
        var logger = new ListLogger();
        await TlsPlaceholder.CreateMissingAsync(new Dictionary<string, string> { ["a"] = "a.test", ["b"] = "b.test" }, "default",
            (_, _) => throw new CommandLineToolNotFoundException("kubectl"), logger, CancellationToken.None);
        Assert.Equal(LogLevel.Warning, Assert.Single(logger.Levels));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_secrets_are_created_before_the_deploy_of_a_gateway_with_an_issuer(bool withIssuer)
    {
        var builder = DistributedApplication.CreateBuilder();
        builder.AddPulumiStack("my-app", "dev");
        var aks = builder.AddPulumiKubernetes("aks", builder.Rg("aks"));
        var api = builder.AddProject("api", ApiPath).WithHttpEndpoint(targetPort: 8080).WithExternalHttpEndpoints();
        var gateway = aks.AddGateway("web").WithGatewayClass("nginx").WithRoute("/", api.GetEndpoint("http"));
        if (withIssuer) gateway.WithTls(aks.AddCertManager("cert-manager").AddIssuer("le").WithLetsEncryptStaging("a@example.com").WithHttp01Solver());
        else gateway.WithTls("own-secret");

#pragma warning disable ASPIREPIPELINES001
        var annotation = aks.Resource.Annotations.OfType<PipelineStepAnnotation>().Single();
        var steps = annotation.CreateStepsAsync(new PipelineStepFactoryContext { PipelineContext = null!, Resource = aks.Resource }).GetAwaiter().GetResult();
#pragma warning restore ASPIREPIPELINES001

        Assert.Equal(withIssuer, steps.Any(s => s.Name == "aks-tls-placeholder-aks"));
    }

    [Fact]
    public async Task The_temporary_secrets_are_created_after_provisioning_and_before_the_deploy()
    {
        var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
        {
            Args = ["--operation", "publish", "--step", "diagnostics"], DisableDashboard = true,
        });
        builder.AddPulumiStack("my-app", "dev");
        var aks = builder.AddPulumiKubernetes("aks", builder.Rg("aks"));
        var api = builder.AddProject("api", ApiPath).WithHttpEndpoint(targetPort: 8080).WithExternalHttpEndpoints();
        aks.AddGateway("web").WithGatewayClass("nginx").WithRoute("/", api.GetEndpoint("http"))
            .WithTls(aks.AddCertManager("cert-manager").AddIssuer("le").WithLetsEncryptStaging("a@example.com").WithHttp01Solver());
        IReadOnlyList<PipelineStep> steps = [];
        builder.Pipeline.AddPipelineConfiguration(context => { steps = context.Steps; return Task.CompletedTask; });
        using var app = builder.Build();
        await app.RunAsync();

        // The resources' own configurations have run by the time the steps are read here.
        var placeholder = Assert.Single(steps, s => s.Name == "aks-tls-placeholder-aks");
        Assert.Contains("pulumi-provision-my-app", placeholder.DependsOnSteps);
        Assert.Contains("aks-tls-placeholder-aks", Assert.Single(steps, s => s.Name == "pulumi-deploy-my-app").DependsOnSteps);
    }

    private sealed class ListLogger : ILogger
    {
        public List<LogLevel> Levels { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Levels.Add(logLevel);
    }
}
