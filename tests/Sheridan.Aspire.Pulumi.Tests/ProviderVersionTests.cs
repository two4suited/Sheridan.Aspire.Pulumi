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
            b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env"));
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

    private const string Infra = "urn:pulumi:dev::p::random:index/randomId:RandomId::infra";

    private static string State(string providerName, string extra = "")
    {
        var provider = $"urn:pulumi:dev::p::pulumi:providers:random::{providerName}::1";
        return $$$"""
            {"deployment":{"resources":[
              {"urn":"{{{Infra}}}","provider":"{{{provider}}}"},
              {"urn":"urn:pulumi:dev::p::random:index/randomId:RandomId::app","provider":"{{{provider}}}"}
              {{{extra}}}
            ]}}
            """;
    }

    [Theory]
    [InlineData("default", null, false)]
    [InlineData("default", "4.16.0", true)]
    [InlineData("default_4_16_0", "4.16.0", false)]
    [InlineData("default_4_16_0", "4.21.6", true)]
    [InlineData("default_4_16_0", null, true)]
    [InlineData("defaultK8s", "4.16.0", false)]
    public void Untargeted_resources_on_another_default_provider_move(string provider, string? pinned, bool moves)
    {
        var versions = pinned is null ? [] : new Dictionary<string, string> { ["random"] = pinned };

        var moving = PulumiProviderVersions.OnOtherProviders(State(provider), versions, new HashSet<string> { Infra });

        Assert.Equal(moves ? ["app"] : [], moving.Select(m => m.Name));
    }

    [Fact]
    public void A_replacement_that_is_still_to_be_deleted_is_left_alone()
    {
        var old = $$$""",{"urn":"{{{Infra}}}","delete":true,"provider":"urn:pulumi:dev::p::pulumi:providers:random::default::1"}""";

        var moving = PulumiProviderVersions.OnOtherProviders(
            State("default_4_16_0", old), new Dictionary<string, string> { ["random"] = "4.16.0" }, new HashSet<string>());

        Assert.Empty(moving);
    }
}
