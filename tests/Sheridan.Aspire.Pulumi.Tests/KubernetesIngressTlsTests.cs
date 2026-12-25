using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>The hosts in the TLS section of an Ingress.</summary>
public sealed class KubernetesIngressTlsTests
{
    private static readonly string ApiPath = TestProjects.Create("Ingress.Api.csproj");

    [Theory]
    [InlineData("one.example.com", "api.example.com", "hosts: - one.example.com - api.example.com ")]
    [InlineData(null, "api.example.com", "hosts: - api.example.com ")]
    [InlineData("one.example.com", "ONE.example.com", "hosts: - one.example.com ")]
    public async Task Hosts_of_paths_are_in_the_TLS_section_too(string? hostname, string pathHost, string expected)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            var aks = builder.AddPulumiKubernetes("aks", builder.Rg("aks"));
            var api = builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint(targetPort: 8080).WithExternalHttpEndpoints().WithComputeEnvironment(aks);
            var ingress = aks.AddIngress("public").WithPath(pathHost, "/", api.GetEndpoint("http")).WithTls("own-secret");
            if (hostname is not null) ingress.WithHostname(hostname);
        });
        var flat = string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        var tls = flat[flat.IndexOf("tls: - ", StringComparison.Ordinal)..];
        Assert.Contains("secretName: own-secret", tls);
        Assert.Contains(expected, tls);
    }
}
