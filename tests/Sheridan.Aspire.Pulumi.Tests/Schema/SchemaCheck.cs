using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>
/// Checks a generated <c>Pulumi.yaml</c> against <c>azure-native.json</c>, a snapshot of the azure-native schema: resource types and
/// functions, property names at every level, required properties, enum values, and the outputs that <c>${resource.property}</c> reads.
/// The programs are written by hand as dictionaries, so nothing else finds a wrong name before a deployment.
/// </summary>
internal static partial class SchemaCheck
{
    private static readonly Lazy<JsonElement> s_schema = new(() =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Schema", "azure-native.json"))).RootElement);

    /// <summary>The problems found; empty for a valid program.</summary>
    public static List<string> Problems(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        return new Checker((YamlMappingNode)stream.Documents[0].RootNode).Run();
    }

    private sealed class Checker(YamlMappingNode root)
    {
        private readonly List<string> _problems = [];
        private readonly Dictionary<string, YamlNode> _resources = Section(root, "resources");
        private readonly Dictionary<string, YamlNode> _variables = Section(root, "variables");
        private readonly Dictionary<string, YamlNode> _config = Section(root, "config");

        public List<string> Run()
        {
            foreach (var (id, node) in _resources) CheckResource(id, (YamlMappingNode)node);
            foreach (var (id, node) in _variables) CheckValue($"variables.{id}", node, "any");
            foreach (var (id, node) in Section(root, "outputs")) CheckValue($"outputs.{id}", node, "any");
            return _problems;
        }

        private void CheckResource(string id, YamlMappingNode resource)
        {
            var type = Text(resource, "type")!;
            var properties = Child(resource, "properties") ?? new YamlMappingNode();
            var where = $"{id} ({type})";
            if (Child(resource, "options") is { } options) CheckValue($"{where} options", options, "any");
            if (!type.StartsWith("azure-native:", StringComparison.Ordinal))
                CheckValue(where, properties, "any");
            else if (s_schema.Value.GetProperty("resources").TryGetProperty(type, out var definition))
                CheckObject(where, properties, definition.GetProperty("inputs"));
            else
                _problems.Add($"{where}: the type is not in azure-native.json. If it is new, run update-schema.mjs.");
        }

        private void CheckObject(string where, YamlNode node, JsonElement definition)
        {
            if (node is not YamlMappingNode map)
            {
                if (!IsExpression(node)) _problems.Add($"{where}: should be an object.");
                else CheckValue(where, node, "any");
                return;
            }
            if (IsFunction(map)) { CheckValue(where, map, "any"); return; }
            var properties = definition.GetProperty("properties");
            foreach (var (key, value) in Entries(map))
            {
                if (properties.TryGetProperty(key, out var type)) CheckValue($"{where}.{key}", value, type.GetString()!);
                else _problems.Add($"{where}.{key}: no such property.");
            }
            if (definition.TryGetProperty("required", out var required))
                foreach (var name in required.EnumerateArray().Select(r => r.GetString()!).Where(n => !map.Children.ContainsKey(new YamlScalarNode(n))))
                    _problems.Add($"{where}: the required property '{name}' is missing.");
        }

        private void CheckValue(string where, YamlNode node, string type)
        {
            switch (node)
            {
                case YamlScalarNode scalar:
                    CheckReferences(where, scalar.Value ?? "");
                    if (!IsExpression(node)) CheckLiteral(where, scalar.Value ?? "", type);
                    break;
                case YamlMappingNode map when IsFunction(map):
                    foreach (var (key, value) in Entries(map))
                        if (key == "fn::invoke") CheckInvoke(where, (YamlMappingNode)value);
                        else CheckValue($"{where}.{key}", value, "any");
                    break;
                case YamlMappingNode map when type.StartsWith('#'):
                    CheckObject(where, map, Type(type));
                    break;
                case YamlMappingNode map:
                    if (type is not "any" && !type.StartsWith("{}", StringComparison.Ordinal)) _problems.Add($"{where}: should be {type}, not an object.");
                    foreach (var (key, value) in Entries(map)) CheckValue($"{where}.{key}", value, type.StartsWith("{}", StringComparison.Ordinal) ? type[2..] : "any");
                    break;
                case YamlSequenceNode list:
                    if (type is not "any" && !type.StartsWith("[]", StringComparison.Ordinal)) _problems.Add($"{where}: should be {type}, not a list.");
                    foreach (var (value, i) in list.Children.Select((v, i) => (v, i))) CheckValue($"{where}[{i}]", value, type.StartsWith("[]", StringComparison.Ordinal) ? type[2..] : "any");
                    break;
            }
        }

        private void CheckLiteral(string where, string value, string type)
        {
            var valid = type switch
            {
                "any" or "string" => true,
                "boolean" => value is "true" or "false",
                "integer" => long.TryParse(value, CultureInfo.InvariantCulture, out _),
                "number" => double.TryParse(value, CultureInfo.InvariantCulture, out _),
                _ => type[0] == '#' && Type(type).TryGetProperty("enum", out var values) && values.EnumerateArray().Any(v => v.ToString() == value),
            };
            if (!valid) _problems.Add($"{where}: '{value}' is not a valid {type}.");
        }

        private void CheckInvoke(string where, YamlMappingNode invoke)
        {
            var function = Text(invoke, "function")!;
            var arguments = Child(invoke, "arguments") ?? new YamlMappingNode();
            if (!function.StartsWith("azure-native:", StringComparison.Ordinal)) CheckValue(where, arguments, "any");
            else if (!s_schema.Value.GetProperty("functions").TryGetProperty(function, out var definition)) _problems.Add($"{where}: the function {function} is not in azure-native.json.");
            else
            {
                CheckObject($"{where} ({function})", arguments, definition.GetProperty("inputs"));
                if (Text(invoke, "return") is { } output && !definition.GetProperty("outputs").TryGetProperty(output, out _)) _problems.Add($"{where}: {function} returns no '{output}'.");
            }
        }

        /// <summary>Every <c>${name.a.b}</c> must name a resource, variable or config entry, and properties that it has.</summary>
        private void CheckReferences(string where, string text)
        {
            foreach (Match match in Reference().Matches(text.Replace("$$", "")))
            {
                var name = match.Groups["name"].Value;
                var path = PathPart().Matches(match.Groups["path"].Value).Select(m => m.Value.Trim('.', '[', ']', '"')).ToList();
                if (_config.ContainsKey(name) || name == "pulumi") continue;
                JsonElement outputs;
                if (_resources.TryGetValue(name, out var resource))
                {
                    if (path is [] or ["id" or "urn", ..]) continue;
                    if (!s_schema.Value.GetProperty("resources").TryGetProperty(Text((YamlMappingNode)resource, "type")!, out var definition)) continue;
                    outputs = definition.GetProperty("outputs");
                }
                else if (_variables.TryGetValue(name, out var variable))
                {
                    if (path is [] || variable is not YamlMappingNode map || Child(map, "fn::invoke") is not YamlMappingNode invoke || Text(invoke, "return") is not null) continue;
                    if (!s_schema.Value.GetProperty("functions").TryGetProperty(Text(invoke, "function")!, out var definition)) continue;
                    outputs = definition.GetProperty("outputs");
                }
                else
                {
                    _problems.Add($"{where}: {match.Value} reads '{name}', which the program does not define.");
                    continue;
                }
                if (!HasPath(outputs, path)) _problems.Add($"{where}: {match.Value} reads an output that does not exist.");
            }
        }

        private static bool HasPath(JsonElement properties, List<string> path)
        {
            for (var i = 0; ; )
            {
                if (!properties.TryGetProperty(path[i++], out var property)) return false;
                var type = property.GetString()!;
                for (; i < path.Count && type[0] is '[' or '{'; i++) type = type[2..]; // an index or key
                if (i >= path.Count || type == "any") return true;
                if (type[0] != '#' || !Type(type).TryGetProperty("properties", out properties)) return false;
            }
        }

        private static JsonElement Type(string type) => s_schema.Value.GetProperty("types").GetProperty(type[1..]);
        private static bool IsFunction(YamlMappingNode map) => map.Children.Keys.Any(k => ((YamlScalarNode)k).Value!.StartsWith("fn::", StringComparison.Ordinal));
        private static bool IsExpression(YamlNode node) => node is YamlScalarNode { Value: { } v } && v.Replace("$$", "").Contains("${", StringComparison.Ordinal);
        private static YamlNode? Child(YamlMappingNode map, string key) => map.Children.TryGetValue(new YamlScalarNode(key), out var value) ? value : null;
        private static string? Text(YamlMappingNode map, string key) => (Child(map, key) as YamlScalarNode)?.Value;
        private static IEnumerable<(string, YamlNode)> Entries(YamlMappingNode map) => map.Children.Select(kv => (((YamlScalarNode)kv.Key).Value!, kv.Value));
        private static Dictionary<string, YamlNode> Section(YamlMappingNode root, string name) =>
            Child(root, name) is YamlMappingNode map ? Entries(map).ToDictionary(e => e.Item1, e => e.Item2) : [];
    }

    [GeneratedRegex(@"\$\{(?<name>[A-Za-z_][A-Za-z0-9_-]*)(?<path>(?:\.[A-Za-z0-9_-]+|\[[^\]]+\])*)\}")]
    private static partial Regex Reference();

    [GeneratedRegex(@"\.[A-Za-z0-9_-]+|\[[^\]]+\]")]
    private static partial Regex PathPart();
}
