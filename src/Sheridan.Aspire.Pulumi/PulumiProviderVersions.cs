using System.Text.Json;

namespace Sheridan.Aspire.Pulumi;

/// <summary>The provider plugin versions written into generated programs, so that every machine deploys with the same ones.</summary>
internal static class PulumiProviderVersions
{
    /// <summary>The versions these packages are tested with. azure-native matches tests/.../Schema/azure-native.json.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Defaults = new Dictionary<string, string>
    {
        ["azure-native"] = "3.32.2",
        ["azuread"] = "6.11.4",
        ["kubernetes"] = "4.35.2",
    };

    /// <summary>
    /// The resources of a stack export, outside <paramref name="targeted"/>, whose default provider is not the one the
    /// program's <paramref name="versions"/> give them.
    /// <para>
    /// A targeted update cannot move a package to another default provider while an untargeted resource still uses the old
    /// one ("provider ... has not been registered yet"), so the provision pass targets these too, ignoring their changes.
    /// They can be on several providers, after a deploy that failed halfway.
    /// </para>
    /// </summary>
    internal static List<(string Type, string Name)> OnOtherProviders(
        string stackExportJson, IReadOnlyDictionary<string, string> versions, IReadOnlySet<string> targeted)
    {
        var moving = new List<(string Type, string Name)>();
        if (string.IsNullOrWhiteSpace(stackExportJson)) return moving;
        using var doc = JsonDocument.Parse(stackExportJson);
        if (!doc.RootElement.TryGetProperty("deployment", out var d) || d.ValueKind != JsonValueKind.Object
            || !d.TryGetProperty("resources", out var rs) || rs.ValueKind != JsonValueKind.Array) return moving;
        foreach (var r in rs.EnumerateArray())
        {
            // The old half of a replacement that is still to be deleted shares its URN with the new one.
            if (r.TryGetProperty("delete", out var deleted) && deleted.ValueKind == JsonValueKind.True) continue;
            if (!r.TryGetProperty("urn", out var u) || u.GetString() is not { } urn || targeted.Contains(urn)) continue;
            if (!r.TryGetProperty("provider", out var p) || p.GetString() is not { } reference) continue;
            // "urn:pulumi:<stack>::<project>::pulumi:providers:<package>::<name>::<id>"
            var provider = reference.Split("::");
            if (provider.Length != 5 || (provider[3] != "default" && !provider[3].StartsWith("default_", StringComparison.Ordinal))) continue;
            var package = provider[2][(provider[2].LastIndexOf(':') + 1)..];
            var expected = versions.TryGetValue(package, out var v) ? "default_" + v.Replace('.', '_').Replace('-', '_') : "default";
            if (provider[3] == expected) continue;
            var parts = urn.Split("::", 4);
            if (parts.Length == 4) moving.Add((parts[2][(parts[2].LastIndexOf('$') + 1)..], parts[3]));
        }
        return moving;
    }

    /// <summary>
    /// A copy of a section of a program with the <c>version</c> option on every resource and <c>fn::invoke</c> of a
    /// provider in <paramref name="versions"/>. A version that is already set stays.
    /// </summary>
    internal static Dictionary<string, object?> Pin(Dictionary<string, object?> section, IReadOnlyDictionary<string, string> versions, bool resources) =>
        section.ToDictionary(kv => kv.Key, kv => resources ? PinResource(kv.Value, versions) : PinInvokes(kv.Value, versions));

    /// <summary>A copy of a resource with <c>ignoreChanges: ["*"]</c>, so that an update only moves it to another provider.</summary>
    internal static object? IgnoreChanges(object? resource)
    {
        if (PulumiProgram.Normalize(resource) is not IDictionary<string, object?> map) return resource;
        var options = map.TryGetValue("options", out var o) && PulumiProgram.Normalize(o) is IDictionary<string, object?> existing
            ? new Dictionary<string, object?>(existing) : [];
        options["ignoreChanges"] = new List<object?> { "*" };
        return new Dictionary<string, object?>(map) { ["options"] = options };
    }

    private static object? PinResource(object? resource, IReadOnlyDictionary<string, string> versions)
    {
        if (PinInvokes(resource, versions) is not IDictionary<string, object?> map) return resource;
        if (!map.TryGetValue("type", out var t) || t is not string type) return map;
        var provider = type.StartsWith("pulumi:providers:", StringComparison.Ordinal) ? type["pulumi:providers:".Length..] : type.Split(':')[0];
        if (!versions.TryGetValue(provider, out var version)) return map;
        return WithVersion(map, version);
    }

    private static object? PinInvokes(object? value, IReadOnlyDictionary<string, string> versions) => PulumiProgram.Normalize(value) switch
    {
        IDictionary<string, object?> map => map.ToDictionary(kv => kv.Key, kv =>
            kv.Key == "fn::invoke" && PulumiProgram.Normalize(kv.Value) is IDictionary<string, object?> invoke
                && invoke.TryGetValue("function", out var f) && f is string function && versions.TryGetValue(function.Split(':')[0], out var version)
                ? WithVersion((IDictionary<string, object?>)PinInvokes(invoke, versions)!, version)
                : PinInvokes(kv.Value, versions)),
        IList<object?> list => list.Select(v => PinInvokes(v, versions)).ToList(),
        _ => value,
    };

    private static Dictionary<string, object?> WithVersion(IDictionary<string, object?> map, string version)
    {
        var options = map.TryGetValue("options", out var o) && PulumiProgram.Normalize(o) is IDictionary<string, object?> existing
            ? new Dictionary<string, object?>(existing) : [];
        options.TryAdd("version", version);
        return new Dictionary<string, object?>(map) { ["options"] = options };
    }
}
