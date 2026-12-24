using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>Which of a resource's relationships give it access to another.</summary>
public static class ResourceReferenceExtensions
{
    /// <summary>
    /// The resources this one uses, for role assignments and database users: all it has a relationship to, except the ones
    /// it only waits for.
    /// </summary>
    public static IEnumerable<IResource> UsedResources(this IResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        return resource.Annotations.OfType<ResourceRelationshipAnnotation>().Where(a => a.Type != "WaitFor").Select(a => a.Resource);
    }
}
