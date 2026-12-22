using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi;

/// <summary>
/// A contributor whose stack can be assigned. When the model has exactly one stack, a resource that was not bound with
/// <c>WithPulumiStack</c> is bound to it when the AppHost starts, before any output reference is resolved.
/// </summary>
public interface IPulumiStackBound : IPulumiProgramContributor
{
    /// <summary>The stack this belongs to; null until it is bound.</summary>
    new PulumiStackResource? Stack { get; set; }
}

/// <summary>
/// A resource is not bound to a Pulumi stack and there isn't exactly one stack to fall back to. Unlike an output that is not
/// available yet, this never resolves later, so it is not deferred.
/// </summary>
public sealed class PulumiStackNotBoundException(string resourceName)
    : InvalidOperationException(
        $"'{resourceName}' has not been bound to a Pulumi stack yet; call WithPulumiStack(). " +
        "It is only optional when the AppHost has exactly one stack (AddPulumiStack).")
{
}

public static class PulumiStackBinding
{
    /// <summary>
    /// The stack <paramref name="contributor"/> belongs to: the one it is bound to, else the only stack of the model, or null when
    /// the model has none. Throws <see cref="PulumiStackNotBoundException"/> when it is unbound and the model has several stacks.
    /// </summary>
    public static PulumiStackResource? FindPulumiStack(this DistributedApplicationModel model, IPulumiProgramContributor contributor)
    {
        if (contributor.Stack is { } bound) return bound;
        var stacks = model.Resources.OfType<PulumiStackResource>().Take(2).ToList();
        return stacks.Count > 1 ? throw new PulumiStackNotBoundException(contributor.Name) : stacks.FirstOrDefault();
    }

    /// <summary>Binds every unbound resource to the model's only stack. Does nothing when the model has several (or none).</summary>
    internal static void BindToOnlyStack(DistributedApplicationModel model)
    {
        var stacks = model.Resources.OfType<PulumiStackResource>().Take(2).ToList();
        if (stacks.Count != 1) return;
        foreach (var resource in model.Resources.OfType<IPulumiStackBound>()) resource.Stack ??= stacks[0];
    }

    /// <summary>
    /// Throws when another stack of the model resolves to the same Pulumi stack as <paramref name="stack"/>. Each would run its
    /// own program against the shared state and delete the resources of the other.
    /// </summary>
    internal static void EnsureUnique(DistributedApplicationModel model, PulumiStackResource stack)
    {
        foreach (var other in model.Resources.OfType<PulumiStackResource>())
        {
            if (other == stack || !IsSamePulumiStack(stack, other)) continue;
            throw new InvalidOperationException(
                $"The Pulumi stacks '{stack.Name}' and '{other.Name}' of this AppHost both resolve to stack '{stack.StackName}' of project " +
                $"'{stack.ProjectName}', so each deploy would delete the other's resources. Give them different stack names (or project names)" +
                (!stack.UsesLocalBackend && (stack.Organization is null) != (other.Organization is null)
                    ? ", or call WithOrganization on both if they are in different organizations. " : ". ") +
                $"'Pulumi:Stack' overrides the name of every stack; to override them one by one, set " +
                $"'Pulumi:Stacks:{stack.Name}' and 'Pulumi:Stacks:{other.Name}'.");
        }
    }

    private static bool IsSamePulumiStack(PulumiStackResource a, PulumiStackResource b)
    {
        bool Same(string? x, string? y) => string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        if (!Same(a.StackName, b.StackName) || !Same(a.ProjectName, b.ProjectName)) return false;
        // Compared case-sensitively, since the path of a file backend can be.
        if (PulumiBackend.Canonical(a.BackendUrl) != PulumiBackend.Canonical(b.BackendUrl)) return false;
        // A self-managed backend has no organizations. On Pulumi Cloud, no organization means the login's default one, which
        // can be the one the other stack names.
        return a.UsesLocalBackend || a.Organization is null || b.Organization is null || Same(a.Organization, b.Organization);
    }
}
