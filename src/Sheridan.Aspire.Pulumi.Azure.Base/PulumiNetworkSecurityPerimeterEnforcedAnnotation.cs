using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>
/// Marks a resource as associated with a network security perimeter in Enforced mode (added by <c>WithNetworkSecurityPerimeter</c>).
/// Resources that support it (Key Vault, Storage, Cosmos DB, Event Hubs, Service Bus, SQL Server) then set
/// <c>publicNetworkAccess: SecuredByPerimeter</c>, like the official integration does for
/// <c>NetworkSecurityPerimeterEnforcedAnnotation</c>.
/// </summary>
public sealed class PulumiNetworkSecurityPerimeterEnforcedAnnotation(IResource perimeter, string associationResourceName) : IResourceAnnotation
{
    /// <summary>The perimeter resource.</summary>
    public IResource Perimeter { get; } = perimeter;

    /// <summary>Pulumi program name of the <c>NspAssociation</c>, for resources that must wait for it (<c>dependsOn</c>).</summary>
    public string AssociationResourceName { get; } = associationResourceName;
}
