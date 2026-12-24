using System.Text.Json;
using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary><c>WithHelmValue</c> reads keys and values as <c>helm --set</c> does.</summary>
public sealed class HelmValueTests
{
    private static string Json(params (string Key, string Value)[] pairs) =>
        JsonSerializer.Serialize(AzureKubernetesEnvironmentResource.HelmValues(pairs.ToDictionary(p => p.Key, p => p.Value)));

    [Theory]
    [InlineData("a.b", "v", """{"a":{"b":"v"}}""")]
    [InlineData(@"nodeSelector.kubernetes\.io/os", "linux", """{"nodeSelector":{"kubernetes.io/os":"linux"}}""")]
    [InlineData(@"a\[0\]\=\,", "v", """{"a[0]=,":"v"}""")]
    [InlineData("tolerations[0].key", "gpu", """{"tolerations":[{"key":"gpu"}]}""")]
    [InlineData("a[1]", "v", """{"a":[null,"v"]}""")]
    [InlineData("a[0][1].b", "1", """{"a":[[null,{"b":1}]]}""")]
    [InlineData("a", "{x,y}", """{"a":["x","y"]}""")]
    [InlineData("a", "{1,true,null,}", """{"a":[1,true,null,""]}""")]
    [InlineData("a", @"{x\,y,\}}", """{"a":["x,y","}"]}""")]
    [InlineData("a", @"\{x}", """{"a":"{x}"}""")]
    [InlineData("a", @"x\,y\\z", """{"a":"x,y\\z"}""")]
    [InlineData("a", "x,y", """{"a":"x,y"}""")]
    [InlineData("a", @"C:\dir", """{"a":"C:dir"}""")]
    [InlineData("a", @"C:\\dir", """{"a":"C:\\dir"}""")]
    [InlineData("a", @"\{""x"":1\,""y"":2}", """{"a":"{\u0022x\u0022:1,\u0022y\u0022:2}"}""")]
    [InlineData("a", "True", """{"a":true}""")]
    [InlineData("a", "FALSE", """{"a":false}""")]
    [InlineData("a", " true", """{"a":" true"}""")]
    [InlineData("a", "null", """{"a":null}""")]
    [InlineData("a", "0", """{"a":0}""")]
    [InlineData("a", "-5", """{"a":-5}""")]
    [InlineData("a", "007", """{"a":"007"}""")]
    [InlineData("a", "", """{"a":""}""")]
    [InlineData("a", "${x}", """{"a":"$${x}"}""")]
    public void A_pair_is_read_as_helm_reads_it(string key, string value, string expected) => Assert.Equal(expected, Json((key, value)));

    [Fact]
    public void Pairs_build_up_the_same_maps_and_lists() => Assert.Equal(
        """{"a":{"b":[{"k":"x","v":"y"},"z"]}}""",
        Json(("a.b[0].k", "x"), ("a.b[0].v", "y"), ("a.b[1]", "z")));

    [Theory]
    [InlineData("a..b", "v")]
    [InlineData(".a", "v")]
    [InlineData("a.", "v")]
    [InlineData("[0]", "v")]
    [InlineData("a[", "v")]
    [InlineData("a[x]", "v")]
    [InlineData("a[-1]", "v")]
    [InlineData("a[65537]", "v")]
    [InlineData("a[0]b", "v")]
    [InlineData("a=b", "v")]
    [InlineData("a,b", "v")]
    [InlineData(@"a\", "v")]
    [InlineData("a", "{x")]
    [InlineData("a", "{x}y")]
    public void Syntax_that_cant_be_read_fails_at_the_call(string key, string value)
    {
        var app = DistributedApplication.CreateBuilder();
        var chart = app.AddPulumiKubernetes("aks", app.Rg("aks")).AddHelmChart("c", "oci://example/c", "1.0.0");
        Assert.Throws<ArgumentException>(() => chart.WithHelmValue(key, value));
    }

    [Fact]
    public async Task The_release_gets_the_parsed_values()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            builder.AddPulumiKubernetes("aks", builder.Rg("aks")).AddHelmChart("c", "oci://example/c", "1.0.0")
                .WithHelmValue(@"service.annotations.example\.com/path", "/healthz").WithHelmValue("tolerations[0].key", "gpu").WithHelmValue("off", "null");
        });
        var flat = string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("values: service: annotations: example.com/path: /healthz tolerations: - key: gpu off: null", flat);
    }
}
