using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi;

/// <summary>
/// The variables, resources or outputs of a <see cref="PulumiProgram"/>. Ids are derived from Aspire resource names, and different names can
/// give the same id (<c>api-key</c> and <c>apiKey</c>). Setting an id that already has another definition throws, because one of the two would
/// be missing from the program. Use <see cref="Replace"/> to replace a definition on purpose.
/// </summary>
public sealed class PulumiProgramSection : Dictionary<string, object?>
{
    private readonly PulumiProgram _program;
    private readonly string _kind;
    private readonly Dictionary<string, IResource> _sources = [];

    internal PulumiProgramSection(PulumiProgram program, string kind) => (_program, _kind) = (program, kind);

    /// <summary>Gets or sets a definition.</summary>
    /// <exception cref="InvalidOperationException">The id already has a different definition.</exception>
    public new object? this[string id]
    {
        get => base[id];
        set
        {
            if (!_program.ReplacesDefinitions && TryGetValue(id, out var existing) && !SameDefinition(existing, value))
                throw new InvalidOperationException(
                    $"The Pulumi {_kind} id '{id}' is used twice: by {Describe(_sources.GetValueOrDefault(id), existing)} and by {Describe(_program.Source, value)}. " +
                    "Ids are made from the Aspire resource names (of the parent and the child) without separators, so rename one of the two.");
            Replace(id, value);
        }
    }

    /// <summary>Sets a definition, whether or not the id is in use.</summary>
    public void Replace(string id, object? definition)
    {
        base[id] = definition;
        if (_program.Source is { } source) _sources[id] = source;
        else _sources.Remove(id);
    }

    /// <summary>
    /// What an error about <paramref name="id"/>, which the section defines, calls its definition: the Aspire resource that added it,
    /// with the type and own name of the Azure resource or the value of the output.
    /// </summary>
    public string Describe(string id) => Describe(_sources.GetValueOrDefault(id), base[id]);

    /// <summary>The Aspire resource, and what it defines: the type and own name of an Azure resource, or the value of an output.</summary>
    private static string Describe(IResource? source, object? definition)
    {
        var what = definition is IDictionary<string, object?> map
            ? map.TryGetValue("type", out var type) ? OwnName(map) is { } name ? $"{type} '{name}'" : $"{type}" : null
            : $"{definition}";
        return (source, what) switch
        {
            (null, null) => "another definition",
            (null, _) => what!,
            (_, null) => $"resource '{source.Name}'",
            _ => $"resource '{source.Name}' ({what})",
        };
    }

    private static string? OwnName(IDictionary<string, object?> definition) =>
        definition.TryGetValue("properties", out var p) && p is IDictionary<string, object?> properties
            ? properties.Where(kv => kv.Key.EndsWith("Name", StringComparison.Ordinal) && kv.Key != "resourceGroupName")
                .Select(kv => kv.Value as string).LastOrDefault(v => v is not null && !v.StartsWith("${", StringComparison.Ordinal))
            : null;

    private static bool SameDefinition(object? a, object? b) => (PulumiProgram.Normalize(a), PulumiProgram.Normalize(b)) switch
    {
        (IDictionary<string, object?> x, IDictionary<string, object?> y) =>
            x.Count == y.Count && x.All(kv => y.TryGetValue(kv.Key, out var other) && SameDefinition(kv.Value, other)),
        (IList<object?> x, IList<object?> y) => x.Count == y.Count && x.Zip(y).All(p => SameDefinition(p.First, p.Second)),
        var (x, y) => Equals(x, y),
    };
}
