using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi.Azure.Network;

/// <summary>What a resource's integration needs to know about the private endpoints of the app model.</summary>
public static class PulumiPrivateEndpoints
{
    /// <summary>
    /// Whether a private endpoint targets <paramref name="resource"/> or a child of it (the blobs of a storage account, say).
    /// The resource then turns its public network access off, as the official integrations do.
    /// </summary>
    public static bool HasPrivateEndpoint(this DistributedApplicationModel model, IResource resource) =>
        model.Resources.OfType<PulumiPrivateEndpointResource>().Any(e =>
            ReferenceEquals(e.Target, resource) || e.Target is IResourceWithParent child && ReferenceEquals(child.Parent, resource));

    /// <summary>
    /// Fails when <paramref name="resource"/> has a private endpoint and the SKU of the program resource <paramref name="id"/>
    /// is one <paramref name="supports"/> refuses. Call it after <c>ConfigureInfrastructure</c>, which may set the SKU too.
    /// </summary>
    public static void RequireSkuForPrivateEndpoint(this PulumiProgram program, DistributedApplicationModel model, IResource resource,
        string id, Func<string, bool> supports, string needs)
    {
        if (!model.HasPrivateEndpoint(resource)) return;
        if (program.Resources.TryGetValue(id, out var value) && value is IDictionary<string, object?> definition
            && definition.TryGetValue("properties", out var p) && p is IDictionary<string, object?> properties
            && properties.TryGetValue("sku", out var s) && s is IDictionary<string, object?> sku
            && sku.TryGetValue("name", out var n) && n is string name && !supports(name))
            throw new InvalidOperationException($"'{resource.Name}': a private endpoint needs {needs}, not {name}.");
    }
}
