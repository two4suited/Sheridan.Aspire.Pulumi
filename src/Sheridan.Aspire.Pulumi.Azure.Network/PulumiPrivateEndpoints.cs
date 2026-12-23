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
}
