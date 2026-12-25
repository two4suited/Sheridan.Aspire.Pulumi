using System.Security.Cryptography;
using System.Text;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Sheridan.Aspire.Pulumi.Azure.Network;

/// <summary>
/// Pulumi equivalents of Aspire.Hosting.Azure.Network's extension methods (AddAzureVirtualNetwork becomes
/// AddPulumiVirtualNetwork, and so on; the <c>WithX</c> / subnet / rule methods keep their upstream names).
/// All network resources are expected to be provisioned by the same Pulumi stack because they reference each other by
/// Pulumi resource name. <c>WithLocation</c>, <c>WithPulumiStack</c> come from
/// <see cref="PulumiAzureExtensions"/>.
/// </summary>
public static class NetworkExtensions
{
    private const string DefaultAddressPrefix = "10.0.0.0/16";

    // ---- Virtual network & subnets ------------------------------------------------------------------------------------

    /// <summary>Adds a virtual network provisioned by Pulumi (AddAzureVirtualNetwork).</summary>
    public static IResourceBuilder<PulumiVirtualNetworkResource> AddPulumiVirtualNetwork(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup, string? addressPrefix = null) =>
        builder.AddPulumiAzureResource(new PulumiVirtualNetworkResource(name, addressPrefix ?? DefaultAddressPrefix), resourceGroup).ExcludeFromManifest().HideInRunMode();

    /// <summary>Adds a subnet to the virtual network. <paramref name="subnetName"/> defaults to <paramref name="name"/>.</summary>
    public static IResourceBuilder<PulumiSubnetResource> AddSubnet(
        this IResourceBuilder<PulumiVirtualNetworkResource> builder, string name, string addressPrefix, string? subnetName = null)
    {
        // An explicit subnet name is validated; otherwise it is the Aspire resource name, shortened with a hash only if it does not conform.
        var azureName = subnetName is null
            ? AzureNaming.ComposeScoped(AzureNameKind.Subnet, name)
            : AzureNaming.ValidateOverride(AzureNameKind.Subnet, subnetName, nameof(subnetName));
        var subnet = new PulumiSubnetResource(name, azureName, addressPrefix, builder.Resource);
        builder.Resource.Subnets.Add(subnet);
        return builder.ApplicationBuilder.AddResource(subnet)
            .WithParentRelationship(builder)
            .ExcludeFromManifest().HideInRunMode();
    }

    /// <summary>Delegates the subnet to an Azure service (e.g. 'Microsoft.App/environments'); <paramref name="name"/> defaults to the service name.</summary>
    public static IResourceBuilder<PulumiSubnetResource> WithServiceDelegation(
        this IResourceBuilder<PulumiSubnetResource> builder, string serviceName, string? name = null)
    {
        // Again for the same service (e.g. after WithDelegatedSubnet added it): only the name can change.
        var index = builder.Resource.Delegations.FindIndex(d => string.Equals(d.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));
        if (index < 0) builder.Resource.Delegations.Add((serviceName, name ?? serviceName));
        else if (name is not null) builder.Resource.Delegations[index] = (serviceName, name);
        return builder;
    }

    /// <summary>Attaches a NAT gateway to the subnet.</summary>
    public static IResourceBuilder<PulumiSubnetResource> WithNatGateway(
        this IResourceBuilder<PulumiSubnetResource> builder, IResourceBuilder<PulumiNatGatewayResource> natGateway)
    {
        builder.Resource.NatGateway = natGateway.Resource;
        return builder;
    }

    /// <summary>Attaches a network security group to the subnet.</summary>
    /// <exception cref="InvalidOperationException">The rule shorthands (<c>AllowInbound</c>, ...) already created a group for the subnet.</exception>
    public static IResourceBuilder<PulumiSubnetResource> WithNetworkSecurityGroup(
        this IResourceBuilder<PulumiSubnetResource> builder, IResourceBuilder<PulumiNetworkSecurityGroupResource> nsg)
    {
        if (builder.Resource.NetworkSecurityGroup is { IsImplicitlyCreated: true })
            throw new InvalidOperationException(
                $"The subnet '{builder.Resource.Name}' already has a network security group created by AllowInbound, DenyInbound, AllowOutbound or DenyOutbound, and its rules would be lost. "
                + "Call WithNetworkSecurityGroup before those methods, which then add their rules to the given group, or use only one of the two.");
        builder.Resource.NetworkSecurityGroup = nsg.Resource;
        return builder;
    }

    /// <summary>
    /// Marks a compute resource (e.g. a container app environment) as using the subnet. Records a
    /// <see cref="PulumiDelegatedSubnetAnnotation"/> that compute integrations can read to wire up VNet integration, and delegates the
    /// subnet to the service an <see cref="IPulumiDelegatedSubnetResource"/> needs.
    /// </summary>
    /// <exception cref="InvalidOperationException">The resource already uses another subnet, or the subnet is delegated to another service.</exception>
    public static IResourceBuilder<T> WithDelegatedSubnet<T>(this IResourceBuilder<T> builder, IResourceBuilder<PulumiSubnetResource> subnet)
        where T : IResource
    {
        if (builder.Resource is IPulumiDelegatedSubnetResource { DelegatedSubnetServiceName: var service })
        {
            var current = builder.Resource.Annotations.OfType<PulumiDelegatedSubnetAnnotation>().LastOrDefault()?.Subnet;
            if (current is not null && current != subnet.Resource)
                throw new InvalidOperationException($"'{builder.Resource.Name}' already uses the subnet '{current.Name}'; it can't also use '{subnet.Resource.Name}'.");
            if (subnet.Resource.Delegations.FirstOrDefault(d => !string.Equals(d.ServiceName, service, StringComparison.OrdinalIgnoreCase)) is { ServiceName: { } other })
                throw new InvalidOperationException(
                    $"The subnet '{subnet.Resource.Name}' is delegated to '{other}', but '{builder.Resource.Name}' needs it delegated to '{service}'. Use a separate subnet.");
            subnet.WithServiceDelegation(service);
        }
        builder.WithAnnotation(new PulumiDelegatedSubnetAnnotation(subnet.Resource));
        return builder;
    }

    // ---- Subnet rule shortcuts (implicit '{subnet}-nsg') -----------------------------------------------------------------

    public static IResourceBuilder<PulumiSubnetResource> AllowInbound(this IResourceBuilder<PulumiSubnetResource> builder,
        string? port = null, string? from = null, string? to = null, SecurityRuleProtocol? protocol = null, int? priority = null, string? name = null) =>
        builder.AddRule(SecurityRuleAccess.Allow, SecurityRuleDirection.Inbound, port, from, to, protocol, priority, name);

    public static IResourceBuilder<PulumiSubnetResource> DenyInbound(this IResourceBuilder<PulumiSubnetResource> builder,
        string? port = null, string? from = null, string? to = null, SecurityRuleProtocol? protocol = null, int? priority = null, string? name = null) =>
        builder.AddRule(SecurityRuleAccess.Deny, SecurityRuleDirection.Inbound, port, from, to, protocol, priority, name);

    public static IResourceBuilder<PulumiSubnetResource> AllowOutbound(this IResourceBuilder<PulumiSubnetResource> builder,
        string? port = null, string? from = null, string? to = null, SecurityRuleProtocol? protocol = null, int? priority = null, string? name = null) =>
        builder.AddRule(SecurityRuleAccess.Allow, SecurityRuleDirection.Outbound, port, from, to, protocol, priority, name);

    public static IResourceBuilder<PulumiSubnetResource> DenyOutbound(this IResourceBuilder<PulumiSubnetResource> builder,
        string? port = null, string? from = null, string? to = null, SecurityRuleProtocol? protocol = null, int? priority = null, string? name = null) =>
        builder.AddRule(SecurityRuleAccess.Deny, SecurityRuleDirection.Outbound, port, from, to, protocol, priority, name);

    private static IResourceBuilder<PulumiSubnetResource> AddRule(this IResourceBuilder<PulumiSubnetResource> builder,
        SecurityRuleAccess access, SecurityRuleDirection direction, string? port, string? from, string? to,
        SecurityRuleProtocol? protocol, int? priority, string? name)
    {
        var subnet = builder.Resource;
        if (subnet.NetworkSecurityGroup is null)
        {
            var nsg = new PulumiNetworkSecurityGroupResource($"{subnet.Name}-nsg")
            {
                IsImplicitlyCreated = true,
                Stack = subnet.Parent.Stack,
                Location = subnet.Parent.Location,
                ResourceGroup = subnet.Parent.ResourceGroup,
            };
            builder.ApplicationBuilder.AddResource(nsg).WithParentRelationship(builder).ExcludeFromManifest().HideInRunMode();
            subnet.NetworkSecurityGroup = nsg;
        }

        var rules = subnet.NetworkSecurityGroup.SecurityRules;
        // Generated names embed ports and CIDRs ('*', '10.0.0.0/24'), which are not legal in rule names: sanitize (hashing when lossy).
        var parts = string.Join('-', new[] { access.ToString().ToLowerInvariant(), direction.ToString().ToLowerInvariant(), port, from, to }.Where(p => !string.IsNullOrEmpty(p)));
        var ruleName = name ?? AzureNaming.ComposeScoped(AzureNameKind.NetworkSecurityRule, parts);
        // Rules that differ only in protocol or priority get '-2', '-3', ... as upstream.
        for (var i = 2; name is null && rules.Any(r => string.Equals(r.Name, ruleName, StringComparison.OrdinalIgnoreCase)); i++)
            ruleName = AzureNaming.ComposeScoped(AzureNameKind.NetworkSecurityRule, $"{parts}-{i}");

        rules.Add(new AzureSecurityRule
        {
            Name = ruleName,
            Access = access,
            Direction = direction,
            Priority = priority ?? NextPriority(subnet.NetworkSecurityGroup),
            Protocol = protocol ?? SecurityRuleProtocol.Any,
            SourceAddressPrefix = from ?? "*",
            DestinationAddressPrefix = to ?? "*",
            DestinationPortRange = port ?? "*",
        });
        return builder;
    }

    private static int NextPriority(PulumiNetworkSecurityGroupResource nsg)
    {
        var next = nsg.SecurityRules.Count == 0 ? 100 : nsg.SecurityRules.Max(r => r.Priority) + 100;
        return next <= 4096 ? next : throw new InvalidOperationException(
            $"No priority is left for another rule in '{nsg.Name}': a generated one is 100 above the highest, and Azure allows 4096 at most. Pass the priority.");
    }

    // ---- NSG / public IP / NAT gateway ---------------------------------------------------------------------------------

    public static IResourceBuilder<PulumiNetworkSecurityGroupResource> AddPulumiNetworkSecurityGroup(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup) =>
        builder.AddPulumiAzureResource(new PulumiNetworkSecurityGroupResource(name), resourceGroup).ExcludeFromManifest().HideInRunMode();

    public static IResourceBuilder<PulumiNetworkSecurityGroupResource> WithSecurityRule(
        this IResourceBuilder<PulumiNetworkSecurityGroupResource> builder, AzureSecurityRule rule)
    {
        builder.Resource.SecurityRules.Add(rule);
        return builder;
    }

    public static IResourceBuilder<PulumiPublicIPAddressResource> AddPulumiPublicIPAddress(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup) =>
        builder.AddPulumiAzureResource(new PulumiPublicIPAddressResource(name), resourceGroup).ExcludeFromManifest().HideInRunMode();

    public static IResourceBuilder<PulumiNatGatewayResource> AddPulumiNatGateway(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup) =>
        builder.AddPulumiAzureResource(new PulumiNatGatewayResource(name), resourceGroup).ExcludeFromManifest().HideInRunMode();

    public static IResourceBuilder<PulumiNatGatewayResource> WithPublicIPAddress(
        this IResourceBuilder<PulumiNatGatewayResource> builder, IResourceBuilder<PulumiPublicIPAddressResource> publicIPAddress)
    {
        builder.Resource.PublicIPAddresses.Add(publicIPAddress.Resource);
        return builder;
    }

    // ---- Private endpoints & DNS -----------------------------------------------------------------------------------------

    /// <summary>
    /// Gets or creates the private DNS zone for a private link zone name such as 'privatelink.blob.core.windows.net', and links it to
    /// <paramref name="virtualNetwork"/>. There is one zone per name (and stack), with a link for each virtual network, as upstream;
    /// a network with <see cref="WithOwnPrivateDnsZones"/> gets its own instead.
    /// </summary>
    public static IResourceBuilder<PulumiPrivateDnsZoneResource> GetOrCreatePrivateDnsZone(
        this IDistributedApplicationBuilder builder, string zoneName, PulumiVirtualNetworkResource virtualNetwork)
    {
        if (virtualNetwork.HasOwnPrivateDnsZones)
        {
            var own = builder.Resources.OfType<PulumiPrivateDnsZoneResource>()
                .FirstOrDefault(z => z.IsOwn && z.VirtualNetwork == virtualNetwork && z.ZoneName.Equals(zoneName, StringComparison.OrdinalIgnoreCase));
            return own is not null
                ? builder.CreateResourceBuilder(own)
                : builder.AddPrivateDnsZone($"{zoneName.Replace('.', '-')}-{virtualNetwork.Name}", zoneName, virtualNetwork);
        }

        // A network bound to another stack needs a zone of its own: Pulumi YAML can't link to it from here.
        var existing = builder.Resources.OfType<PulumiPrivateDnsZoneResource>()
            .FirstOrDefault(z => !z.IsOwn && z.ZoneName.Equals(zoneName, StringComparison.OrdinalIgnoreCase) &&
                (z.Stack is null || virtualNetwork.Stack is null || z.Stack == virtualNetwork.Stack));
        if (existing is not null)
        {
            existing.Link(virtualNetwork);
            return builder.CreateResourceBuilder(existing);
        }

        var name = zoneName.Replace('.', '-');
        if (builder.Resources.OfType<PulumiPrivateDnsZoneResource>().Any(z => !z.IsOwn && z.ZoneName.Equals(zoneName, StringComparison.OrdinalIgnoreCase)))
            name = $"{name}-{virtualNetwork.Name}";
        return builder.AddPrivateDnsZone(name, zoneName, virtualNetwork);
    }

    private static IResourceBuilder<PulumiPrivateDnsZoneResource> AddPrivateDnsZone(
        this IDistributedApplicationBuilder builder, string name, string zoneName, PulumiVirtualNetworkResource virtualNetwork)
    {
        // Aspire allows 64 characters.
        if (name.Length > 64)
            name = $"{name[..55].TrimEnd('-')}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..8]}";
        var zone = new PulumiPrivateDnsZoneResource(name, zoneName, virtualNetwork)
        {
            Stack = virtualNetwork.Stack,
            Location = virtualNetwork.Location,
            ResourceGroup = virtualNetwork.PrivateDnsZoneResourceGroup ?? virtualNetwork.ResourceGroup,
            IsOwn = virtualNetwork.HasOwnPrivateDnsZones,
        };
        return builder.AddResource(zone).ExcludeFromManifest().HideInRunMode();
    }

    /// <summary>
    /// Gives the virtual network private DNS zones of its own instead of a link to the ones the networks share. Needed when a
    /// resource has private endpoints in two networks, as both write the same record: call it on the network added last, before its
    /// private endpoints. The network then doesn't resolve endpoints in other networks. Azure allows one zone of a name in a
    /// resource group, so pass <paramref name="resourceGroup"/> when the network's own group has the shared zones.
    /// </summary>
    public static IResourceBuilder<PulumiVirtualNetworkResource> WithOwnPrivateDnsZones(
        this IResourceBuilder<PulumiVirtualNetworkResource> builder, IResourceBuilder<PulumiAzureResourceGroupResource>? resourceGroup = null)
    {
        var network = builder.Resource;
        if (builder.ApplicationBuilder.Resources.OfType<PulumiPrivateDnsZoneResource>().FirstOrDefault(z => z.VirtualNetworks.Contains(network)) is { } linked)
            throw new InvalidOperationException(
                $"'{network.Name}' is linked to the private DNS zone '{linked.Name}' already. Call WithOwnPrivateDnsZones before AddPrivateEndpoint and GetOrCreatePrivateDnsZone.");
        network.HasOwnPrivateDnsZones = true;
        network.PrivateDnsZoneResourceGroup = resourceGroup?.Resource;
        return builder;
    }

    /// <summary>
    /// Adds a private endpoint for the target in the subnet, plus the linked private DNS zone it registers in. For a target with
    /// endpoints in two virtual networks, see <see cref="WithOwnPrivateDnsZones"/>.
    /// </summary>
    public static IResourceBuilder<PulumiPrivateEndpointResource> AddPrivateEndpoint<TTarget>(
        this IResourceBuilder<PulumiSubnetResource> subnet, IResourceBuilder<TTarget> target)
        where TTarget : IResource, IPulumiPrivateEndpointTarget
    {
        var app = subnet.ApplicationBuilder;
        var zone = app.GetOrCreatePrivateDnsZone(target.Resource.PrivateDnsZoneName, subnet.Resource.Parent);
        var endpoint = new PulumiPrivateEndpointResource($"{subnet.Resource.Name}-{target.Resource.Name}-pe", subnet.Resource, target.Resource, zone.Resource)
        {
            Stack = subnet.Resource.Parent.Stack,
            Location = subnet.Resource.Parent.Location,
            ResourceGroup = subnet.Resource.Parent.ResourceGroup,
        };
        foreach (var extra in target.Resource.AdditionalPrivateDnsZoneNames)
            endpoint.AdditionalDnsZones.Add(app.GetOrCreatePrivateDnsZone(extra, subnet.Resource.Parent).Resource);
        return app.AddResource(endpoint)
            .WithParentRelationship(subnet)
            .ExcludeFromManifest().HideInRunMode();
    }

    /// <summary>
    /// Exposes an Azure resource id (a Pulumi expression such as <c>${other.id}</c> or a literal ARM id) as a private endpoint target,
    /// for resources whose own Pulumi integration does not implement <see cref="IPulumiPrivateEndpointTarget"/>.
    /// </summary>
    public static IResourceBuilder<PulumiPrivateLinkTargetResource> AddPulumiPrivateLinkTarget(
        this IDistributedApplicationBuilder builder, string name, string resourceIdExpression, string privateLinkGroupId, string privateDnsZoneName) =>
        builder.AddResource(new PulumiPrivateLinkTargetResource(name, resourceIdExpression, privateLinkGroupId, privateDnsZoneName)).ExcludeFromManifest().HideInRunMode();

    // ---- Network security perimeter --------------------------------------------------------------------------------------

    public static IResourceBuilder<PulumiNetworkSecurityPerimeterResource> AddPulumiNetworkSecurityPerimeter(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup) =>
        builder.AddPulumiAzureResource(new PulumiNetworkSecurityPerimeterResource(name), resourceGroup).ExcludeFromManifest().HideInRunMode();

    public static IResourceBuilder<PulumiNetworkSecurityPerimeterResource> WithAccessRule(
        this IResourceBuilder<PulumiNetworkSecurityPerimeterResource> builder, AzureNspAccessRule rule)
    {
        builder.Resource.AccessRules.Add(rule);
        return builder;
    }

    /// <summary>
    /// Associates a Pulumi-provisioned Azure resource with the perimeter's default profile. In Enforced mode (the default) a Key Vault,
    /// Storage account, Cosmos DB account, Event Hubs or Service Bus namespace or SQL server created here also gets
    /// <c>publicNetworkAccess: SecuredByPerimeter</c>; override it with <c>ConfigureInfrastructure</c>. Learning mode and existing
    /// resources are not modified.
    /// </summary>
    public static IResourceBuilder<T> WithNetworkSecurityPerimeter<T>(this IResourceBuilder<T> target,
        IResourceBuilder<PulumiNetworkSecurityPerimeterResource> nsp,
        NetworkSecurityPerimeterAssociationAccessMode accessMode = NetworkSecurityPerimeterAssociationAccessMode.Enforced,
        string? associationName = null)
        where T : IResource, IPulumiAzureResourceWithId
    {
        if (target.Resource is IResourceWithParent child)
            throw new ArgumentException(
                $"'{target.Resource.Name}' is part of '{child.Parent.Name}': associate that resource with the perimeter.", nameof(target));
        associationName ??= $"{target.Resource.Name}-association";
        nsp.Resource.Associations.Add((target.Resource, accessMode, associationName));
        if (accessMode == NetworkSecurityPerimeterAssociationAccessMode.Enforced)
            target.Resource.Annotations.Add(new PulumiNetworkSecurityPerimeterEnforcedAnnotation(
                nsp.Resource, nsp.Resource.AssociationResourceName(associationName)));
        return target;
    }
}
