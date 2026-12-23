using System.Globalization;
using System.Text;

namespace Sheridan.Aspire.Pulumi.Azure.Kubernetes;

/// <summary>
/// Reads the key and value of one <c>helm --set key=value</c> as Helm's <c>strvals</c> parser does: the official integration passes them
/// to <c>helm</c> as they are. A backslash takes the next character literally, <c>name[n]</c> indexes a list, <c>{a,b}</c> is a list value,
/// and <c>true</c>, <c>false</c>, <c>null</c> and integers are typed. One difference: a comma outside a list, which Helm reads as the
/// start of the next pair and rejects without one, is part of the value.
/// </summary>
internal static class HelmSetSyntax
{
    private const int MaxIndex = 65536; // Helm's limit

    /// <summary>The path of a key: map keys (<see cref="string"/>) and list indexes (<see cref="int"/>).</summary>
    public static List<object> ParseKey(string key)
    {
        var path = new List<object>();
        var name = new StringBuilder();
        var named = true; // whether a name is being read; false right after ']'
        for (var i = 0; i < key.Length; i++)
        {
            var c = key[i];
            if (c == '.' || c == '[')
            {
                if (named) AddName();
                if (c == '.')
                {
                    named = true;
                    continue;
                }
                var end = key.IndexOf(']', i + 1);
                if (end < 0 || !int.TryParse(key.AsSpan(i + 1, end - i - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index > MaxIndex)
                    throw Invalid($"'[' needs a list index from 0 to {MaxIndex} and a closing ']'");
                path.Add(index);
                i = end;
                named = false;
                continue;
            }
            if (!named) throw Invalid("only '.' or '[' can follow ']'");
            if (c is '=' or ',') throw Invalid($"'{c}' must be escaped as '\\{c}'");
            if (c == '\\')
            {
                if (++i == key.Length) throw Invalid("it ends with a single '\\'");
                c = key[i];
            }
            name.Append(c);
        }
        if (named) AddName();
        return path;

        void AddName()
        {
            if (name.Length == 0) throw Invalid("it has an empty part");
            path.Add(name.ToString());
            name.Clear();
        }

        ArgumentException Invalid(string why) => new($"The Helm value key '{key}' can't be read as 'helm --set' would: {why}.", nameof(key));
    }

    /// <summary>A string, <see cref="bool"/>, <see cref="long"/>, null, or for <c>{a,b}</c> a list of these.</summary>
    public static object? ParseValue(string value)
    {
        if (!value.StartsWith('{')) return Typed(Unescape(value, 0, stopAtComma: false, out _));

        var list = new List<object?>();
        var start = 1;
        while (true)
        {
            var item = Unescape(value, start, stopAtComma: true, out var end);
            if (end == value.Length) throw Invalid("a list must end with '}'");
            list.Add(Typed(item));
            if (value[end] == '}')
                return end == value.Length - 1 ? list : throw Invalid("nothing can follow the '}' of a list (write '\\{' for a value that starts with '{')");
            start = end + 1;
        }

        ArgumentException Invalid(string why) => new($"The Helm value '{value}' can't be read as 'helm --set' would: {why}.", nameof(value));
    }

    // Reads from start to the end, or in a list to the next unescaped ',' or '}'.
    private static string Unescape(string value, int start, bool stopAtComma, out int end)
    {
        var text = new StringBuilder();
        for (end = start; end < value.Length; end++)
        {
            var c = value[end];
            if (stopAtComma && c is ',' or '}') break;
            if (c == '\\')
            {
                if (++end == value.Length) break; // Helm drops a trailing backslash
                c = value[end];
            }
            text.Append(c);
        }
        return text.ToString();
    }

    private static object? Typed(string value) =>
        value.Equals("true", StringComparison.OrdinalIgnoreCase) ? true
        : value.Equals("false", StringComparison.OrdinalIgnoreCase) ? false
        : value.Equals("null", StringComparison.OrdinalIgnoreCase) ? null
        : value == "0" || value.Length > 0 && value[0] != '0' && long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
            ? long.Parse(value, CultureInfo.InvariantCulture)
            : value;
}
