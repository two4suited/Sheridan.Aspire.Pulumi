using System.Text.Json;
using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Issue #407: generated programs name the provider versions.</summary>
public class ProviderVersionTests
{
    private static string Flat(string yaml) =>
        string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public void Resources_and_invokes_get_the_version_and_keep_their_options()
    {
        var program = new PulumiProgram();
        program.Variables["client"] = new Dictionary<string, object?>
        {
            ["fn::invoke"] = new Dictionary<string, object?> { ["function"] = "azure-native:authorization:getClientConfig" },
        };
        program.Resources["rg"] = new Dictionary<string, object?>
        {
            ["type"] = "azure-native:resources:ResourceGroup",
            ["options"] = new Dictionary<string, object?> { ["protect"] = true },
        };
        program.Resources["other"] = new Dictionary<string, object?> { ["type"] = "random:index/randomId:RandomId" };

        var yaml = Flat(program.ToYaml("p", "d"));

        Assert.Contains("function: azure-native:authorization:getClientConfig options: version: 3.32.2", yaml);
        Assert.Contains("type: azure-native:resources:ResourceGroup options: protect: true version: 3.32.2", yaml);
        Assert.EndsWith("other: type: random:index/randomId:RandomId outputs: {}", yaml);
        // The program itself is not changed, so a later override applies.
        Assert.DoesNotContain("version", ((Dictionary<string, object?>)((Dictionary<string, object?>)program.Resources["rg"]!)["options"]!).Keys);
    }

    [Theory]
    [InlineData("3.1.0", "options: version: 3.1.0")]
    [InlineData(null, null)]
    public async Task WithProviderVersion_replaces_or_removes_the_version(string? version, string? expected)
    {
        var yaml = Flat(await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev").WithProviderVersion("azure-native", version);
            b.AddPulumiAzureContainerAppEnvironment("env");
        }));

        if (expected is null) Assert.DoesNotContain("version: 3.", yaml);
        else
        {
            Assert.Contains(expected, yaml);
            Assert.DoesNotContain("3.32.2", yaml);
        }
    }

    [Fact]
    public void The_azure_native_version_is_the_one_the_schema_tests_use()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Sheridan.Aspire.Pulumi.slnx"))) dir = dir.Parent;
        using var schema = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(dir!.FullName, "tests/Sheridan.Aspire.Pulumi.Tests/Schema/azure-native.json")));

        Assert.Equal(schema.RootElement.GetProperty("version").GetString(), new PulumiProgram().ProviderVersions["azure-native"]);
    }

    private static string State(string providerName, string? version)
    {
        var provider = $"urn:pulumi:dev::p::pulumi:providers:random::{providerName}";
        var inputs = version is null ? "{}" : $$$"""{"version":"{{{version}}}"}""";
        return $$$"""
            {"deployment":{"resources":[
              {"urn":"{{{provider}}}","inputs":{{{inputs}}}},
              {"urn":"urn:pulumi:dev::p::random:index/randomId:RandomId::infra","provider":"{{{provider}}}::1"},
              {"urn":"urn:pulumi:dev::p::random:index/randomId:RandomId::app","provider":"{{{provider}}}::1"}
            ]}}
            """;
    }

    [Theory]
    [InlineData("default", null, null)]
    [InlineData("default", "4.0.0", null)]
    [InlineData("default_4_16_0", "4.16.0", "4.16.0")]
    [InlineData("default_4_16_0", null, "4.16.0")]
    public void The_provision_pass_reads_the_versions_untargeted_resources_use(string provider, string? input, string? expected)
    {
        var targeted = new HashSet<string> { "urn:pulumi:dev::p::random:index/randomId:RandomId::infra" };

        var version = Assert.Single(PulumiProviderVersions.InState(State(provider, input), targeted));

        Assert.Equal(("random", expected), (version.Key, version.Value));
    }

    [Fact]
    public void A_provider_that_no_untargeted_resource_uses_stays_pinned()
    {
        var targeted = new HashSet<string>
        {
            "urn:pulumi:dev::p::random:index/randomId:RandomId::infra", "urn:pulumi:dev::p::random:index/randomId:RandomId::app",
        };

        Assert.Empty(PulumiProviderVersions.InState(State("default", null), targeted));
        Assert.Empty(PulumiProviderVersions.InState("", targeted));
    }
}
