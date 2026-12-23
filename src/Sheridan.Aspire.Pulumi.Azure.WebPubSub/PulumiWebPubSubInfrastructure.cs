using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Provisioning;

namespace Sheridan.Aspire.Pulumi.Azure.WebPubSub;

/// <summary>
/// Infrastructure handed to <c>ConfigureInfrastructure</c> on a Pulumi Web PubSub service. Port of the Azure.Provisioning
/// WebPubSub overlay (root: <c>WebPubSubService</c>). Properties use azure-native names,
/// e.g. <c>WebPubSubService.Set("tls.clientCertEnabled", true)</c>.
/// </summary>
public sealed class PulumiWebPubSubInfrastructure(PulumiInfrastructure inner, AzureWebPubSubResource owner) : PulumiInfrastructure(inner.Program)
{
    /// <summary>The <c>azure-native:webpubsub:WebPubSub</c>. Throws for one declared with AsExisting/PublishAsExisting.</summary>
    public PulumiResourceNode WebPubSubService => owner.ExistingServiceName is null
        ? GetResource(owner.Id)
        : throw new InvalidOperationException($"'{owner.Name}' is an existing Web PubSub service; there is no resource to configure.");

    /// <summary>The hub resources (<c>azure-native:webpubsub:WebPubSubHub</c>) of this service.</summary>
    [Obsolete("Hubs are provisioned separately, as upstream does; use ConfigureInfrastructure on the hub builder returned by AddHub.")]
    public IEnumerable<PulumiResourceNode> Hubs => owner.Hubs.Select(h => GetResource($"{owner.Id}{h.Id}"));
}

/// <summary>
/// Infrastructure handed to <c>ConfigureInfrastructure</c> on a hub (upstream's <c>WebPubSubHub</c> root), e.g.
/// <c>Hub.Set("properties.anonymousConnectPolicy", "allow")</c>. Handler URLs that read an output of the same stack
/// are filled in after this runs.
/// </summary>
public sealed class PulumiWebPubSubHubInfrastructure(PulumiInfrastructure inner, AzureWebPubSubHubResource owner) : PulumiInfrastructure(inner.Program)
{
    /// <summary>The <c>azure-native:webpubsub:WebPubSubHub</c>.</summary>
    public PulumiResourceNode Hub => GetResource($"{owner.Parent.Id}{owner.Id}");
}

public static class PulumiWebPubSubInfrastructureExtensions
{
    /// <summary>Customizes a hub's resource before the program is emitted.</summary>
    public static IResourceBuilder<AzureWebPubSubHubResource> ConfigureInfrastructure(
        this IResourceBuilder<AzureWebPubSubHubResource> builder, Action<PulumiWebPubSubHubInfrastructure> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var owner = builder.Resource;
        return PulumiInfrastructureExtensions.ConfigureInfrastructure(builder, infra => configure(new PulumiWebPubSubHubInfrastructure(infra, owner)));
    }

    /// <summary>Pulumi equivalent of the overlay's <c>ConfigureInfrastructure</c>: customize the Web PubSub resources before the program is emitted.</summary>
    public static IResourceBuilder<AzureWebPubSubResource> ConfigureInfrastructure(
        this IResourceBuilder<AzureWebPubSubResource> builder, Action<PulumiWebPubSubInfrastructure> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var owner = builder.Resource;
        return PulumiInfrastructureExtensions.ConfigureInfrastructure(builder, infra => configure(new PulumiWebPubSubInfrastructure(infra, owner)));
    }
}
