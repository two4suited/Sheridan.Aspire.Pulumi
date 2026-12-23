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
