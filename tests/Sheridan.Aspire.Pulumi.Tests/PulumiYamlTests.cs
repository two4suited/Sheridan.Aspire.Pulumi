using System.Globalization;
using Sheridan.Aspire.Pulumi;
using Xunit;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>The YAML writer: any text and map key reads back as it was, and numbers don't depend on the culture.</summary>
public sealed class PulumiYamlTests
{
    private static YamlMappingNode Parse(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        return (YamlMappingNode)stream.Documents[0].RootNode;
    }

    private static YamlMappingNode Tags(Dictionary<string, object?> tags, out string yaml)
    {
        var program = new PulumiProgram();
        program.Resources["r"] = new Dictionary<string, object?> { ["type"] = "t:x:Y", ["properties"] = new Dictionary<string, object?> { ["tags"] = tags } };
        yaml = program.ToYaml("p", "d");
        return (YamlMappingNode)Parse(yaml)["resources"]["r"]["properties"]["tags"];
    }

    public static TheoryData<string> Texts =>
    [
        "", "plain", "My API \U0001F680", "caf\u00E9 \u65E5\u672C \U00020000", "quote \" back\\slash 'single' <a&b>+", "line\r\nbreak\ttab",
        "\0\u0001\u001B\u007F\u0085\u00A0\u2028\u2029\uFEFF\uFFFE", "\\uD83D", "${res.id} $${literal}", "# no comment: here",
    ];

    [Theory]
    [MemberData(nameof(Texts))]
    public void Any_text_reads_back_the_same_as_a_value_and_as_a_key(string text)
    {
        var tags = Tags(new() { ["value"] = text, [text] = "key" }, out var yaml);
        Assert.Equal(text, ((YamlScalarNode)tags["value"]).Value);
        Assert.Contains(text, tags.Children.Keys.Select(k => ((YamlScalarNode)k).Value));
        Assert.DoesNotMatch(@"\\u[dD][89a-fA-F]", yaml.Replace(@"\\", "")); // go-yaml rejects surrogate escapes

        var config = (YamlMappingNode)Parse(PulumiBackend.RenderStackFile(null, new Dictionary<string, string> { ["app:key"] = text }, null))["config"];
        Assert.Equal(text, ((YamlScalarNode)config["app:key"]).Value);
    }

    [Fact]
    public void Half_a_surrogate_pair_becomes_a_replacement_character() => Assert.Equal("\"a\\uFFFDb\"", PulumiYaml.Quote("a\uD83Db"));

    [Theory]
    [InlineData("cost: center")]
    [InlineData("#hash")]
    [InlineData("123")]
    [InlineData("true")]
    [InlineData("No")]
    [InlineData("null")]
    [InlineData("- item")]
    [InlineData("ends:")]
    [InlineData("line\n")]
    [InlineData("*alias")]
    public void Unusual_keys_are_quoted(string key)
    {
        var node = Assert.Single(Tags(new() { [key] = "v" }, out _).Children).Key;
        Assert.Equal(key, ((YamlScalarNode)node).Value);
        Assert.Equal(ScalarStyle.DoubleQuoted, ((YamlScalarNode)node).Style);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("fn::invoke")]
    [InlineData("azure-native:location")]
    [InlineData("alb.networking.azure.io/alb-name")]
    public void Usual_keys_stay_as_they_are(string key) => Assert.Equal(key, PulumiYaml.Key(key));

    [Fact]
    public void Numbers_are_written_as_numbers_in_every_culture()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            var tags = Tags(new()
            {
                ["decimal"] = 0.5m, ["float"] = 1.5f, ["double"] = -2.25, ["short"] = (short)-3, ["uint"] = 4u, ["ulong"] = ulong.MaxValue, ["byte"] = (byte)6, ["text"] = "0.5",
            }, out _);
            Assert.Equal(["0.5", "1.5", "-2.25", "-3", "4", "18446744073709551615", "6", "0.5"], tags.Children.Values.Select(v => ((YamlScalarNode)v).Value));
            Assert.All(tags.Children.Values.SkipLast(1), v => Assert.Equal(ScalarStyle.Plain, ((YamlScalarNode)v).Style));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }
}
