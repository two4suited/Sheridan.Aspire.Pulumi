using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>
/// Checks a generated <c>Pulumi.yaml</c> against <c>azure-native.json</c>, a snapshot of the azure-native schema: resource types and
/// functions, property names at every level, required properties, the type of values, the values of closed enums (most enums take other
/// strings too), and the outputs that <c>${resource.property}</c> reads.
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
            if (Child(resource, "options") is { } value and not YamlMappingNode) _problems.Add($"{where}: options should be an object, not {value}.");
            if (Child(resource, "options") is YamlMappingNode options)
            {
                foreach (var (key, option) in Entries(options))
                {
                    if (!s_options.Contains(key)) _problems.Add($"{where}: no such resource option: {key}.");
                    CheckValue($"{where} options.{key}", option, "any");
                }
            }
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
                _problems.Add($"{where}: should be an object.");
                return;
            }
            if (IsFunction(map)) { CheckValue(where, map, "any"); return; }
            if (definition.TryGetProperty("discriminator", out var discriminator))
            {
                var value = Text(map, discriminator.GetString()!);
                if (value is not null && definition.GetProperty("mapping").TryGetProperty(value, out var chosen)) CheckObject(where, map, Type(chosen.GetString()!));
                else _problems.Add($"{where}: '{value}' is not a valid {discriminator.GetString()}.");
                return;
            }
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
                    CheckReferences(where, scalar.Value ?? "", type);
                    if (!IsExpression(node)) CheckLiteral(where, scalar, type);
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

        private void CheckLiteral(string where, YamlScalarNode scalar, string type)
        {
            var value = scalar.Value ?? "";
            var plain = scalar.Style == ScalarStyle.Plain; // Pulumi takes a quoted value as a string, whatever it holds
            var valid = type switch
            {
                "any" or "string" => true,
                "boolean" => plain && value is ("true" or "false"),
                "integer" => plain && long.TryParse(value, CultureInfo.InvariantCulture, out _),
                "number" => plain && double.TryParse(value, CultureInfo.InvariantCulture, out _),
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
        private void CheckReferences(string where, string text, string type)
        {
            text = text.Replace("$$", "");
            if (Reference().Replace(text, "").Contains("${", StringComparison.Ordinal)) _problems.Add($"{where}: '{text}' has a malformed reference.");
            // Text around a reference makes a string of the whole.
            if (Reference().Match(text) is { Success: true } first && first.Length != text.Length) CheckKind(where, text, "string", type);
            foreach (Match match in Reference().Matches(text))
            {
                var name = match.Groups["name"].Value;
                var path = PathPart().Matches(match.Groups["path"].Value).Select(m => m.Value.Trim('.', '[', ']', '"')).ToList();
                if (_config.ContainsKey(name) || name == "pulumi") continue;
                JsonElement outputs;
                if (_resources.TryGetValue(name, out var resource))
                {
                    if (path is [])
                    {
                        CheckKind(where, match.Value, "{}any", type);
                        continue;
                    }
                    if (!s_schema.Value.GetProperty("resources").TryGetProperty(Text((YamlMappingNode)resource, "type")!, out var definition)) continue;
                    outputs = definition.GetProperty("outputs");
                }
                else if (_variables.TryGetValue(name, out var variable))
                {
                    if (variable is not YamlMappingNode map || Child(map, "fn::invoke") is not YamlMappingNode invoke) continue;
                    if (!s_schema.Value.GetProperty("functions").TryGetProperty(Text(invoke, "function")!, out var definition)) continue;
                    if (Text(invoke, "return") is { } returned) path.Insert(0, returned);
                    if (path is []) continue;
                    outputs = definition.GetProperty("outputs");
                }
                else
                {
                    _problems.Add($"{where}: {match.Value} reads '{name}', which the program does not define.");
                    continue;
                }
                if ((resource is not null && path is ["id" or "urn"] ? "string" : TypeOf(outputs, path)) is not { } output) _problems.Add($"{where}: {match.Value} reads an output that does not exist.");
                else if (match.Length == text.Length) CheckKind(where, match.Value, output, type);
            }
        }

        /// <summary>Compares only the kind of value: outputs have object types of their own.</summary>
        private void CheckKind(string where, string text, string actual, string expected)
        {
            static string Kind(string type) => type[0] switch
            {
                '[' => "list",
                '{' => "object",
                '#' => Type(type).TryGetProperty("enum", out _) ? "string" : "object",
                _ => type,
            };
            var (from, to) = (Kind(actual), Kind(expected));
            // Pulumi converts numbers and booleans to strings, but not strings to anything else.
            var valid = from == to || from == "any" || to == "any" || (from, to) is ("boolean" or "integer" or "number", "string") or ("integer", "number") or ("number", "integer");
            if (!valid) _problems.Add($"{where}: {text} is of type {from}, not a valid {expected}.");
        }

        /// <summary>The type of a property path; "any" when the schema doesn't say, null when it doesn't exist.</summary>
        private static string? TypeOf(JsonElement properties, List<string> path)
        {
            for (var i = 0; ; )
            {
                if (!properties.TryGetProperty(path[i++], out var property)) return null;
                var type = property.GetString()!;
                for (; i < path.Count && type[0] is '[' or '{'; i++) type = type[2..]; // an index or key
                if (i >= path.Count || type == "any") return type;
                if (type[0] != '#') return null;
                if (!Type(type).TryGetProperty("properties", out properties)) return Type(type).TryGetProperty("mapping", out _) ? "any" : null;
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

    private static readonly HashSet<string> s_options =
        ["additionalSecretOutputs", "aliases", "customTimeouts", "deletedWith", "deleteBeforeReplace", "dependsOn", "ignoreChanges", "import", "parent", "pluginDownloadURL", "protect", "provider", "providers", "replaceOnChanges", "retainOnDelete", "version"];

    [GeneratedRegex(@"\$\{(?<name>[A-Za-z_][A-Za-z0-9_-]*)(?<path>(?:\.[A-Za-z0-9_-]+|\[[^\]]+\])*)\}")]
    private static partial Regex Reference();

    [GeneratedRegex(@"\.[A-Za-z0-9_-]+|\[[^\]]+\]")]
    private static partial Regex PathPart();
}
