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
    /// The versions of the default providers that the resources of a stack export outside <paramref name="targeted"/> use,
    /// by package; null is a default provider without a version.
    /// <para>
    /// A targeted update cannot move a package to another default provider while an untargeted resource still uses the old
    /// one ("provider ... has not been registered yet"), so the provision pass writes these and the deploy pass, which is
    /// not targeted, moves everything to the pinned versions.
    /// </para>
    /// </summary>
    internal static Dictionary<string, string?> InState(string stackExportJson, IReadOnlySet<string> targeted)
    {
        var versions = new Dictionary<string, string?>();
        if (string.IsNullOrWhiteSpace(stackExportJson)) return versions;
        using var doc = JsonDocument.Parse(stackExportJson);
        if (!doc.RootElement.TryGetProperty("deployment", out var d) || d.ValueKind != JsonValueKind.Object
            || !d.TryGetProperty("resources", out var rs) || rs.ValueKind != JsonValueKind.Array) return versions;
        var resources = rs.EnumerateArray().ToList();
        var inputs = resources.Where(r => r.TryGetProperty("urn", out _))
            .ToDictionary(r => r.GetProperty("urn").GetString()!,
                r => r.TryGetProperty("inputs", out var i) && i.ValueKind == JsonValueKind.Object && i.TryGetProperty("version", out var v) ? v.GetString() : null);
        var used = new List<(string Package, string? Version)>();
        foreach (var r in resources)
        {
            if (!r.TryGetProperty("urn", out var u) || targeted.Contains(u.GetString()!)) continue;
            if (!r.TryGetProperty("provider", out var p) || p.GetString() is not { } reference) continue;
            // "urn:pulumi:<stack>::<project>::pulumi:providers:<package>::<name>::<id>"
            var parts = reference.Split("::");
            if (parts.Length != 5 || !parts[3].StartsWith("default", StringComparison.Ordinal)) continue;
            var package = parts[2][(parts[2].LastIndexOf(':') + 1)..];
            // "default" has no version; "default_1_2_3" records it in its inputs, and in its name.
            var version = parts[3] == "default" ? null
                : inputs.GetValueOrDefault(string.Join("::", parts[..4])) ?? parts[3]["default_".Length..].Replace('_', '.');
            used.Add((package, version));
        }
        // Resources of one package on several versions are rare (set by hand); the most used one wins.
        foreach (var package in used.GroupBy(x => x.Package))
            versions[package.Key] = package.GroupBy(x => x.Version).MaxBy(g => g.Count())!.Key;
        return versions;
    }

    /// <summary>
    /// A copy of a section of a program with the <c>version</c> option on every resource and <c>fn::invoke</c> of a
    /// provider in <paramref name="versions"/>. A version that is already set stays.
    /// </summary>
    internal static Dictionary<string, object?> Pin(Dictionary<string, object?> section, IReadOnlyDictionary<string, string> versions, bool resources) =>
        section.ToDictionary(kv => kv.Key, kv => resources ? PinResource(kv.Value, versions) : PinInvokes(kv.Value, versions));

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
