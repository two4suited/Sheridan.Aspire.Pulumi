using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sheridan.Aspire.Pulumi;

/// <summary>Writes strings and map keys for the generated YAML files, so that Pulumi's YAML parser reads back exactly the same text.</summary>
internal static partial class PulumiYaml
{
    /// <summary>
    /// A double-quoted YAML string. Not JSON: JSON writes a character outside the BMP (an emoji) as two <c>\u</c> escapes, which YAML
    /// doesn't allow. Everything outside printable ASCII is escaped; half a surrogate pair can't be written and becomes U+FFFD.
    /// </summary>
    public static string Quote(string value)
    {
        var sb = new StringBuilder(value.Length + 2).Append('"');
        foreach (var rune in value.EnumerateRunes())
        {
            _ = rune.Value switch
            {
                '"' => sb.Append("\\\""),
                '\\' => sb.Append(@"\\"),
                '\n' => sb.Append(@"\n"),
                '\r' => sb.Append(@"\r"),
                '\t' => sb.Append(@"\t"),
                >= ' ' and <= '~' => sb.Append((char)rune.Value),
                <= 0xFFFF => sb.Append(CultureInfo.InvariantCulture, $"\\u{rune.Value:X4}"),
                _ => sb.Append(CultureInfo.InvariantCulture, $"\\U{rune.Value:X8}"),
            };
        }
        return sb.Append('"').ToString();
    }

    /// <summary>A map key: as is when YAML reads it as the same string, otherwise quoted.</summary>
    public static string Key(string key) => PlainKey().IsMatch(key) && !ReservedWord().IsMatch(key) ? key : Quote(key);

    [GeneratedRegex(@"\A[A-Za-z_](?:[A-Za-z0-9_.:/-]*[A-Za-z0-9_./-])?\z")]
    private static partial Regex PlainKey();

    // Booleans and null, also those of YAML 1.1.
    [GeneratedRegex(@"\A(?:y|n|yes|no|on|off|true|false|null)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedWord();
}
