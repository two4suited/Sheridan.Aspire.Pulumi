using System.Text.RegularExpressions;
using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi;

/// <summary>
/// An annotation by which a resource needs another one that may be in another stack (such as a delegated subnet), so that
/// stack has to be deployed first. References and waits say so by themselves.
/// </summary>
public interface IPulumiStackDependencyAnnotation : IResourceAnnotation
{
    /// <summary>The resource that has to exist.</summary>
    IResource Dependency { get; }
}

/// <summary>A resource that needs another one without referring to it.</summary>
public sealed class PulumiStackDependencyAnnotation(IResource dependency) : IPulumiStackDependencyAnnotation
{
    /// <inheritdoc />
    public IResource Dependency => dependency;
}

/// <summary>
/// What a program can take from another stack. A role assignment is made by the resource it grants access to, but it needs the
/// identity it grants to, so it is written into the program that declares the identity and reads the resource from the other
/// stack. An environment reads the id of a delegated subnet of another stack the same way. Both go through a
/// <c>pulumi:pulumi:StackReference</c> to outputs the other program exports for it.
/// </summary>
internal static class PulumiCrossStack
{
    private static readonly HashSet<string> GrantTypes =
    [
        "azure-native:authorization:RoleAssignment",
        "azure-native:cosmosdb:SqlResourceSqlRoleAssignment",
        "azure-native:redis:AccessPolicyAssignment",
        "azure-native:redisenterprise:AccessPolicyAssignment",
    ];

    private static readonly HashSet<string> PrincipalProperties = ["principalId", "objectId", "objectIdAlias", "user"];

    private const string SubnetType = "azure-native:network:Subnet";

    private static readonly Regex Access = new(@"(?<!\$)((?:\$\$)*)\$\{([A-Za-z0-9_-]+)((?:\.[A-Za-z0-9_]+)*)\}", RegexOptions.Compiled);

    /// <summary>
    /// Adds to <paramref name="program"/>, the program of <paramref name="stack"/>, what it takes from and gives to
    /// <paramref name="others"/>, each the program of another stack as its own resources made it.
    /// </summary>
    public static void Apply(PulumiProgram program, PulumiStackResource stack, IReadOnlyList<(PulumiStackResource Stack, PulumiProgram Program)> others,
        IReadOnlySet<PulumiStackResource> deployedBefore)
    {
        // Decided on the programs as they were, so that both sides of a pair come to the same answer.
        var exports = new Dictionary<string, object?>();
        var removed = new HashSet<string>();
        var imported = new List<(PulumiStackResource Stack, PulumiProgram Program, string Name)>();
        foreach (var (otherStack, other) in others)
        {
            foreach (var (name, resource) in program.Resources)
            {
                if (!Moves(program, resource, other)) continue;
                removed.Add(name);
                foreach (var (root, path) in Reads(resource).Where(r => IsExported(program, r.Root)))
                    exports[OutputName(root, path)] = $"${{{root}{path}}}";
            }
            foreach (var resource in other.Resources.Values)
                foreach (var (root, path) in Reads(resource).Where(r => !Declares(other, r.Root) && IsSubnetId(program, r.Root, r.Path)))
                    exports[OutputName(root, path)] = $"${{{root}{path}}}";
            imported.AddRange(other.Resources.Where(kv => Moves(other, kv.Value, program)).Select(kv => (otherStack, other, kv.Key)));
        }
        foreach (var name in removed) program.Resources.Remove(name);
        // What was ordered after a role assignment that is made elsewhere can't be.
        foreach (var name in program.Resources.Keys.ToList())
            program.Resources.Replace(name, WithoutDependencies(program.Resources[name], removed));

        foreach (var (otherStack, other, name) in imported)
        {
            var definition = WithoutDependencies(other.Resources[name], other.Resources.Keys.ToHashSet());
            foreach (var (root, _) in Reads(definition).ToList())
                if (other.Variables.TryGetValue(root, out var variable) && !IsExported(other, root)) program.Variables.TryAdd(root, variable);
            program.AddInfraResource(name, "", (Dictionary<string, object?>)Rewrite(definition,
                (root, path) => IsExported(other, root) ? Read(program, stack, otherStack, root, path, deployedBefore) : null)!);
        }

        foreach (var (otherStack, other) in others)
            foreach (var name in program.Resources.Keys.ToList())
                program.Resources.Replace(name, Rewrite(program.Resources[name],
                    (root, path) => !Declares(program, root) && IsSubnetId(other, root, path) ? Read(program, stack, otherStack, root, path, deployedBefore) : null));

        foreach (var (name, value) in exports) program.Outputs.Replace(name, value);
    }

    /// <summary>A role assignment of <paramref name="from"/> for an identity that <paramref name="to"/> declares.</summary>
    private static bool Moves(PulumiProgram from, object? resource, PulumiProgram to)
    {
        if (PulumiProgram.Normalize(resource) is not IDictionary<string, object?> map || Get(map, "type") is not string type
            || !GrantTypes.Contains(type)) return false;
        List<string> Missing(object? value) => Reads(value).Select(r => r.Root).Where(r => r != "pulumi" && !Declares(from, r)).ToList();
        if (PulumiProgram.Normalize(Get(map, "properties")) is not IDictionary<string, object?> properties) return false;
        // Only when it is the identity that is elsewhere. A role on something elsewhere, such as a subnet, stays with its identity.
        var principal = Missing(properties.Where(p => PrincipalProperties.Contains(p.Key)).Select(p => p.Value).ToList());
        var rest = Missing(properties.Where(p => !PrincipalProperties.Contains(p.Key)).Select(p => p.Value).ToList());
        return principal.Count > 0 && rest.Count == 0 && principal.All(r => Declares(to, r));
    }

    private static bool Declares(PulumiProgram program, string name) =>
        program.Resources.ContainsKey(name) || program.Variables.ContainsKey(name) || program.Configuration.ContainsKey(name);

    /// <summary>
    /// A variable that reads nothing of the stack (the client config) is the same in every program, so it is copied rather than exported.
    /// A config entry, such as the parameter that names an existing resource group, can have another value in each stack.
    /// </summary>
    private static bool IsExported(PulumiProgram program, string name) =>
        program.Resources.ContainsKey(name) || program.Configuration.ContainsKey(name) || program.Variables.TryGetValue(name, out var v) && Reads(v).Any();

    private static bool IsSubnetId(PulumiProgram program, string root, string path) =>
        path == ".id" && program.Resources.TryGetValue(root, out var v)
        && PulumiProgram.Normalize(v) is IDictionary<string, object?> map && Get(map, "type") as string == SubnetType;

    private static object? Get(IDictionary<string, object?> map, string key) => map.TryGetValue(key, out var value) ? value : null;

    private static string OutputName(string root, string path) => $"xs_{root}{path.Replace('.', '_')}";

    /// <summary>The expression that reads the output of <paramref name="from"/>, adding the stack reference it goes through.</summary>
    private static string Read(PulumiProgram program, PulumiStackResource stack, PulumiStackResource from, string root, string path,
        IReadOnlySet<PulumiStackResource> deployedBefore)
    {
        if (!deployedBefore.Contains(from))
            throw new InvalidOperationException(
                $"Stack '{stack.Name}' would read stack '{from.Name}', which is not deployed before it. Call DependsOnStack on '{stack.Name}', " +
                "or put what belongs together in one stack.");
        if (PulumiBackend.Canonical(stack.BackendUrl) != PulumiBackend.Canonical(from.BackendUrl))
            throw new InvalidOperationException(
                $"Stack '{stack.Name}' reads stack '{from.Name}', which is in another Pulumi backend. Give both the same backend.");
        var reference = "stackRef" + new string([.. from.Name.Where(char.IsAsciiLetterOrDigit)]);
        var organization = from.UsesLocalBackend ? "organization" : from.Organization ?? "${pulumi.organization}";
        program.AddInfraResource(reference, "pulumi:pulumi:StackReference", new()
        {
            ["type"] = "pulumi:pulumi:StackReference",
            ["properties"] = new Dictionary<string, object?> { ["name"] = $"{organization}/{from.ProjectName}/{from.StackName}" },
        });
        return $"${{{reference}.outputs[\"{OutputName(root, path)}\"]}}";
    }

    private static IEnumerable<(string Root, string Path)> Reads(object? value) => PulumiProgram.Normalize(value) switch
    {
        string s => Access.Matches(s).Select(m => (m.Groups[2].Value, m.Groups[3].Value)),
        IDictionary<string, object?> map => map.Values.SelectMany(Reads),
        IList<object?> list => list.SelectMany(Reads),
        _ => [],
    };

    private static object? Rewrite(object? value, Func<string, string, string?> replace) => PulumiProgram.Normalize(value) switch
    {
        string s => Access.Replace(s, m => replace(m.Groups[2].Value, m.Groups[3].Value) is { } r ? m.Groups[1].Value + r : m.Value),
        IDictionary<string, object?> map => map.ToDictionary(kv => kv.Key, kv => Rewrite(kv.Value, replace)),
        IList<object?> list => list.Select(v => Rewrite(v, replace)).ToList(),
        var other => other,
    };

    private static object? WithoutDependencies(object? resource, HashSet<string> names)
    {
        if (names.Count == 0 || PulumiProgram.Normalize(resource) is not IDictionary<string, object?> map
            || PulumiProgram.Normalize(Get(map, "options")) is not IDictionary<string, object?> options
            || PulumiProgram.Normalize(Get(options, "dependsOn")) is not IList<object?> dependsOn) return resource;
        var kept = dependsOn.Where(d => !Reads(d).Any(r => names.Contains(r.Root))).ToList();
        if (kept.Count == dependsOn.Count) return resource;
        var newOptions = new Dictionary<string, object?>(options);
        if (kept.Count > 0) newOptions["dependsOn"] = kept;
        else newOptions.Remove("dependsOn"); // an empty list would be written as null
        var result = new Dictionary<string, object?>(map) { ["options"] = newOptions };
        if (newOptions.Count == 0) result.Remove("options");
        return result;
    }
}
