using Sheridan.Aspire.Pulumi.Provisioning;

namespace Sheridan.Aspire.Pulumi.Azure.FrontDoor;

/// <summary>
/// Infrastructure handed to <c>ConfigureInfrastructure</c> on a Pulumi Front Door. Port of the Azure.Provisioning CDN overlay
/// for the types the integration creates (profile, endpoint, origin group, origin, route). Properties use azure-native names, e.g.
/// <c>GetRoute("api").Set("patternsToMatch", new[] { "/api/*" })</c>.
/// </summary>
public sealed class PulumiFrontDoorInfrastructure(PulumiInfrastructure inner, AzureFrontDoorResource owner) : PulumiInfrastructure(inner.Program)
{
    /// <summary>The <c>azure-native:cdn:Profile</c> resource.</summary>
    public PulumiResourceNode Profile => owner.ExistingProfileName is null
        ? GetResource(owner.Id)
        : throw new InvalidOperationException($"'{owner.Name}' is an existing Front Door profile; there is no resource to configure.");

    /// <summary>The <c>azure-native:cdn:Profile</c> resource; the upstream overlay's <c>CdnProfile</c> root name (same node as <see cref="Profile"/>).</summary>
    public PulumiResourceNode CdnProfile => Profile;

    /// <summary>The <c>azure-native:cdn:AFDEndpoint</c> for the named origin resource (its Aspire resource name).</summary>
    public PulumiResourceNode GetEndpoint(string originName) => GetResource(owner.EndpointId(originName));

    /// <summary>The <c>azure-native:cdn:AFDOriginGroup</c> for the named origin resource.</summary>
    public PulumiResourceNode GetOriginGroup(string originName) => GetResource(owner.OriginGroupId(originName));

    /// <summary>The <c>azure-native:cdn:AFDOrigin</c> for the named origin resource.</summary>
    public PulumiResourceNode GetOrigin(string originName) => GetResource(owner.OriginId(originName));

    /// <summary>The <c>azure-native:cdn:Route</c> for the named origin resource.</summary>
    public PulumiResourceNode GetRoute(string originName) => GetResource(owner.RouteId(originName));
}
