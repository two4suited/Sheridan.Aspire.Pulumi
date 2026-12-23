namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>A Pulumi-provisioned Azure resource whose Azure names can be composed (or pinned) by the naming layer.</summary>
public interface IPulumiAzureNamed : IPulumiAzureResource
{
    /// <summary>Explicit names keyed by (kind, suffix); see <see cref="PulumiAzureExtensions.WithAzureName{T}"/>.</summary>
    IDictionary<(AzureNameKind Kind, string? Suffix), string> NameOverrides { get; }
}

/// <summary>Name overrides that keep track of the pairs that were asked for, to find the ones nothing uses.</summary>
internal sealed class AzureNameOverrides : Dictionary<(AzureNameKind Kind, string? Suffix), string>
{
    public HashSet<(AzureNameKind Kind, string? Suffix)> Supported { get; } = [];
}

public static class AzureNamingExtensions
{
    /// <summary>
    /// Returns the override registered for (kind, suffix) or composes <c>{project}-{resource}[-{suffix}]-{stack}</c> from
    /// the stack's <see cref="PulumiStackResource.ProjectName"/>, the Aspire resource name and the stack name.
    /// </summary>
    public static string NameFor(this IPulumiAzureNamed resource, PulumiStackResource stack, AzureNameKind kind, string? suffix = null) =>
        resource.ExplicitName(kind, suffix) ?? AzureNaming.Compose(kind, stack.ProjectName, resource.Name, stack.StackName, suffix, stack.UniqueNameSeed);

    /// <summary>The override registered for (kind, suffix), or null. The pair counts as one that the resource supports.</summary>
    internal static string? ExplicitName(this IPulumiAzureNamed resource, AzureNameKind kind, string? suffix)
    {
        if (resource.NameOverrides is AzureNameOverrides overrides) overrides.Supported.Add((kind, suffix));
        return resource.NameOverrides.TryGetValue((kind, suffix), out var name) ? name : null;
    }

    /// <summary>Throws when an override names something that the resource, as it is configured, doesn't create.</summary>
    internal static void ThrowIfNameOverrideIsUnused(this IPulumiAzureNamed resource)
    {
        if (resource.NameOverrides is not AzureNameOverrides overrides) return;
        var unused = overrides.Keys.Where(k => !overrides.Supported.Contains(k)).ToList();
        if (unused.Count == 0) return;
        static string Show((AzureNameKind Kind, string? Suffix) k) => k.Suffix is null ? $"{k.Kind}" : $"{k.Kind} with suffix \"{k.Suffix}\"";
        throw new InvalidOperationException(
            $"WithAzureName on '{resource.Name}' pins a name that nothing uses: {string.Join(", ", unused.Select(k => $"{Show(k)} ('{overrides[k]}')"))}. " +
            (overrides.Supported.Count == 0
                ? "As it is configured, the resource creates nothing with a name of its own."
                : $"As it is configured, it supports: {string.Join(", ", overrides.Supported.Select(Show))}."));
    }
}
