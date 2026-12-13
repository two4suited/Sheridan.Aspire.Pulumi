using Aspire.Hosting.ApplicationModel;

// Kept in the Network namespace (the type moved here from Sheridan.Aspire.Pulumi.Azure.Network, which forwards to it).
namespace Sheridan.Aspire.Pulumi.Azure.Network;

/// <summary>A Pulumi-provisioned Azure resource with an ARM resource id (as a Pulumi expression, e.g. <c>${vnet.id}</c>).</summary>
public interface IPulumiAzureResourceWithId : IResource
{
    /// <summary>Pulumi interpolation expression yielding the Azure resource id.</summary>
    string IdExpression { get; }
}
