using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.Logging;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Sheridan.Aspire.Pulumi.Azure.Network;

/// <summary>
/// An Azure virtual network provisioned by Pulumi (azure-native), with its subnets as child <c>network:Subnet</c> resources
/// (chained with dependsOn so they are created one at a time, as the Bicep does).
/// </summary>
public sealed class PulumiVirtualNetworkResource(string name, string addressPrefix) : PulumiAzureResource(name), IPulumiAzureResourceWithId, IPulumiExistingResource
{
    /// <summary>Name of an existing virtual network (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, it is looked up instead of created.</summary>
    public string? ExistingNetworkName { get; internal set; }

    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingNetworkName = name;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    public string AddressPrefix { get; } = addressPrefix;
    public List<PulumiSubnetResource> Subnets { get; } = [];

    /// <summary>Set by <c>WithOwnPrivateDnsZones</c>.</summary>
    internal bool HasOwnPrivateDnsZones { get; set; }
    internal PulumiAzureResourceGroupResource? PrivateDnsZoneResourceGroup { get; set; }

    public string IdExpression => $"${{{Id}.id}}";

    public PulumiOutputReference IdOutput => Output("Id");
    public PulumiOutputReference NameOutput => Output("Name");

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
        if (ExistingNetworkName is { } existing)
            AddExistingLookup(program, Id, "azure-native:network:getVirtualNetwork", "virtual network",
                new() { ["resourceGroupName"] = resourceGroup, ["virtualNetworkName"] = existing });
        else
            program.AddInfraResource(Id, "azure-native:network:VirtualNetwork", Yaml.Resource("azure-native:network:VirtualNetwork", Yaml.Map(
                ("virtualNetworkName", NameFor(AzureNameKind.VirtualNetwork)),
                ("resourceGroupName", resourceGroup),
                ("location", location),
                ("addressSpace", Yaml.Map(("addressPrefixes", new List<object?> { AddressPrefix }))),
                ("tags", Yaml.Tags(Name)))));

        string? previous = null;
        foreach (var subnet in Subnets)
        {
            using var subnetScope = program.BeginResource(subnet);
            var props = Yaml.Map(
                ("resourceGroupName", resourceGroup),
                ("virtualNetworkName", $"${{{Id}.name}}"),
                ("subnetName", subnet.SubnetName),
                ("addressPrefix", subnet.AddressPrefix));

            if (subnet.Delegations.Count > 0)
                props["delegations"] = subnet.Delegations
                    .Select(d => (object?)Yaml.Map(("name", d.Name), ("serviceName", d.ServiceName))).ToList();
            if (subnet.NatGateway is { } nat)
                props["natGateway"] = Yaml.Map(("id", nat.IdExpression));
            if (subnet.NetworkSecurityGroup is { } nsg)
                props["networkSecurityGroup"] = Yaml.Map(("id", nsg.IdExpression));

            program.AddInfraResource(subnet.PulumiId, "azure-native:network:Subnet",
                previous is null
                    ? Yaml.Resource("azure-native:network:Subnet", props)
                    : Yaml.Resource("azure-native:network:Subnet", props, $"${{{previous}}}"));
            previous = subnet.PulumiId;
            program.Outputs[$"{subnet.PulumiId}Id"] = $"${{{subnet.PulumiId}.id}}";
        }

        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";
        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        return Task.CompletedTask;
    }
}

/// <summary>A subnet of a <see cref="PulumiVirtualNetworkResource"/>; provisioned by its parent network.</summary>
public sealed class PulumiSubnetResource(string name, string subnetName, string addressPrefix, PulumiVirtualNetworkResource parent)
    : Resource(name), IPulumiAzureResourceWithId
{
    public PulumiVirtualNetworkResource Parent { get; } = parent;
    public string SubnetName { get; } = subnetName;
    public string AddressPrefix { get; } = addressPrefix;
    public List<(string ServiceName, string Name)> Delegations { get; } = [];
    public PulumiNatGatewayResource? NatGateway { get; set; }
    public PulumiNetworkSecurityGroupResource? NetworkSecurityGroup { get; set; }

    /// <summary>Pulumi identifier of the subnet resource (vnet id + subnet id).</summary>
    public string PulumiId => Parent.Id + PulumiAzureProgramExtensions.ToPulumiId(Name);

    public string IdExpression => $"${{{PulumiId}.id}}";

    /// <summary>The subnet's resource id as a stack output reference (output <c>{vnet}{subnet}Id</c>).</summary>
    public PulumiOutputReference IdOutput => new(Parent, $"{PulumiId}Id");
}

/// <summary>A network security group with its security rules.</summary>
public sealed class PulumiNetworkSecurityGroupResource(string name) : PulumiAzureResource(name), IPulumiAzureResourceWithId, IPulumiExistingResource
{
    /// <summary>Name of an existing network security group (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, it is looked up instead of created.</summary>
    public string? ExistingSecurityGroupName { get; internal set; }

    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingSecurityGroupName = name;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    public List<AzureSecurityRule> SecurityRules { get; } = [];

    /// <summary>The Pulumi ids of the rules in the last generated program.</summary>
    internal List<string> SecurityRuleIds { get; } = [];

    /// <summary>True for the <c>{subnet}-nsg</c> group that the subnet's rule shorthands (<c>AllowInbound</c>, ...) create.</summary>
    internal bool IsImplicitlyCreated { get; init; }

    public string IdExpression => $"${{{Id}.id}}";

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
        if (ExistingSecurityGroupName is { } existing)
            AddExistingLookup(program, Id, "azure-native:network:getNetworkSecurityGroup", "network security group",
                new() { ["resourceGroupName"] = resourceGroup, ["networkSecurityGroupName"] = existing });
        else
            program.AddInfraResource(Id, "azure-native:network:NetworkSecurityGroup", Yaml.Resource("azure-native:network:NetworkSecurityGroup", Yaml.Map(
                ("networkSecurityGroupName", NameFor(AzureNameKind.NetworkSecurityGroup)),
                ("resourceGroupName", resourceGroup),
                ("location", location),
                ("tags", Yaml.Tags(Name)))));

        if (SecurityRules.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { Key: var duplicate })
            throw new InvalidOperationException($"The network security group '{Name}' has more than one security rule named '{duplicate}'. Rule names must be unique.");

        var ruleIds = new HashSet<string>(StringComparer.Ordinal);
        SecurityRuleIds.Clear();
        foreach (var rule in SecurityRules)
        {
            // Different names can give the same id ('allow-53-2' and 'allow-532'); the first keeps it.
            var baseId = Id + PulumiAzureProgramExtensions.ToPulumiId(rule.Name.Replace('/', '-'));
            var ruleId = baseId;
            for (var i = 2; !ruleIds.Add(ruleId); i++) ruleId = $"{baseId}_{i}";
            SecurityRuleIds.Add(ruleId);
            program.AddInfraResource(ruleId, "azure-native:network:SecurityRule", Yaml.Resource("azure-native:network:SecurityRule", Yaml.Map(
                ("resourceGroupName", resourceGroup),
                ("networkSecurityGroupName", $"${{{Id}.name}}"),
                ("securityRuleName", AzureNaming.ValidateOverride(AzureNameKind.NetworkSecurityRule, rule.Name)),
                ("description", rule.Description),
                ("priority", rule.Priority),
                ("direction", rule.Direction.ToString()),
                ("access", rule.Access.ToString()),
                ("protocol", rule.Protocol == SecurityRuleProtocol.Any ? "*" : rule.Protocol.ToString()),
                ("sourceAddressPrefix", rule.SourceAddressPrefix),
                ("sourcePortRange", rule.SourcePortRange),
                ("destinationAddressPrefix", rule.DestinationAddressPrefix),
                ("destinationPortRange", rule.DestinationPortRange))));
        }

        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";
        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        return Task.CompletedTask;
    }
}

/// <summary>A Standard-SKU, statically allocated public IP address.</summary>
public sealed class PulumiPublicIPAddressResource(string name) : PulumiAzureResource(name), IPulumiAzureResourceWithId, IPulumiExistingResource
{
    /// <summary>Name of an existing public IP address (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, it is looked up instead of created.</summary>
    public string? ExistingAddressName { get; internal set; }

    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingAddressName = name;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    public string IdExpression => $"${{{Id}.id}}";

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
        if (ExistingAddressName is { } existing)
            AddExistingLookup(program, Id, "azure-native:network:getPublicIPAddress", "public IP address",
                new() { ["resourceGroupName"] = resourceGroup, ["publicIpAddressName"] = existing });
        else
            program.AddInfraResource(Id, "azure-native:network:PublicIPAddress", Yaml.Resource("azure-native:network:PublicIPAddress", Yaml.Map(
                ("publicIpAddressName", NameFor(AzureNameKind.PublicIpAddress)),
                ("resourceGroupName", resourceGroup),
                ("location", location),
                ("publicIPAllocationMethod", "Static"),
                ("sku", Yaml.Map(("name", "Standard"))),
                ("tags", Yaml.Tags(Name)))));

        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";
        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        program.Outputs[$"{Id}IpAddress"] = $"${{{Id}.ipAddress}}";
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        return Task.CompletedTask;
    }
}

/// <summary>A Standard-SKU NAT gateway attached to one or more public IP addresses. Without <c>WithPublicIPAddress</c> it gets one of its own.</summary>
public sealed class PulumiNatGatewayResource(string name) : PulumiAzureResource(name), IPulumiAzureResourceWithId, IPulumiExistingResource
{
    /// <summary>Name of an existing NAT gateway (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, it is looked up instead of created.</summary>
    public string? ExistingGatewayName { get; internal set; }

    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingGatewayName = name;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    public List<PulumiPublicIPAddressResource> PublicIPAddresses { get; } = [];

    /// <summary>Pulumi identifier of the public IP address that is created when none was given.</summary>
    internal string ImplicitPublicIPAddressId => $"{Id}Pip";

    public string IdExpression => $"${{{Id}.id}}";

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
        if (ExistingGatewayName is { } existing)
        {
            // It keeps its own public IP addresses.
            if (PublicIPAddresses.Count > 0)
                throw new InvalidOperationException($"'{Name}' is an existing NAT gateway; public IP addresses can't be added to it.");
            AddExistingLookup(program, Id, "azure-native:network:getNatGateway", "NAT gateway",
                new() { ["resourceGroupName"] = resourceGroup, ["natGatewayName"] = existing });
            AddNatOutputs(program);
            return Task.CompletedTask;
        }

        var props = Yaml.Map(
            ("natGatewayName", NameFor(AzureNameKind.NatGateway)),
            ("resourceGroupName", resourceGroup),
            ("location", location),
            ("sku", Yaml.Map(("name", "Standard"))),
            ("tags", Yaml.Tags(Name)));
        var addresses = PublicIPAddresses.Select(p => p.IdExpression).ToList();
        if (addresses.Count == 0)
        {
            // As upstream: without a public IP address the subnets behind the gateway have no outbound connectivity.
            program.AddInfraResource(ImplicitPublicIPAddressId, "azure-native:network:PublicIPAddress", Yaml.Resource("azure-native:network:PublicIPAddress", Yaml.Map(
                ("publicIpAddressName", NameFor(AzureNameKind.PublicIpAddress, "pip")),
                ("resourceGroupName", resourceGroup),
                ("location", location),
                ("publicIPAllocationMethod", "Static"),
                ("sku", Yaml.Map(("name", "Standard"))),
                ("tags", Yaml.Tags(Name)))));
            addresses.Add($"${{{ImplicitPublicIPAddressId}.id}}");
        }
        props["publicIpAddresses"] = addresses.Select(id => (object?)Yaml.Map(("id", id))).ToList();

        program.AddInfraResource(Id, "azure-native:network:NatGateway", Yaml.Resource("azure-native:network:NatGateway", props));
        AddNatOutputs(program);
        return Task.CompletedTask;
    }

    private void AddNatOutputs(PulumiProgram program)
    {
        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";
        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
    }
}

/// <summary>A private DNS zone linked to one or more virtual networks (no auto-registration).</summary>
public sealed class PulumiPrivateDnsZoneResource(string name, string zoneName, PulumiVirtualNetworkResource virtualNetwork)
    : PulumiAzureResource(name), IPulumiAzureResourceWithId
{
    public string ZoneName { get; } = zoneName;

    /// <summary>The first virtual network the zone is linked to.</summary>
    public PulumiVirtualNetworkResource VirtualNetwork { get; } = virtualNetwork;

    /// <summary>Every virtual network the zone is linked to, <see cref="VirtualNetwork"/> first.</summary>
    public IReadOnlyList<PulumiVirtualNetworkResource> VirtualNetworks => _virtualNetworks ??= [VirtualNetwork];

    private List<PulumiVirtualNetworkResource>? _virtualNetworks;

    internal void Link(PulumiVirtualNetworkResource network)
    {
        if (!VirtualNetworks.Contains(network)) _virtualNetworks!.Add(network);
    }

    /// <summary>True for a zone of a network with <c>WithOwnPrivateDnsZones</c>, which no other network is linked to by default.</summary>
    internal bool IsOwn { get; init; }

    // Named after the network, so the order in which networks are linked doesn't matter.
    internal string LinkId(PulumiVirtualNetworkResource network) => $"{Id}{network.Id}VnetLink";

    public string IdExpression => $"${{{Id}.id}}";

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
        if (IsOwn) ThrowIfTheGroupHasTheZone(context.Model);
        WarnOfSharedRecords(context);
        // A string object of its own tells a name that ConfigureInfrastructure sets, even to the same text, from this one.
        var defaultName = new string(ZoneName.AsSpan());
        program.AddInfraResource(Id, "azure-native:privatedns:PrivateZone", Yaml.Resource("azure-native:privatedns:PrivateZone", Yaml.Map(
            ("resourceGroupName", resourceGroup),
            ("privateZoneName", defaultName),
            ("location", "global"),
            ("tags", Yaml.Tags(Name)))));

        foreach (var network in VirtualNetworks)
        {
            var link = Yaml.Resource("azure-native:privatedns:VirtualNetworkLink", Yaml.Map(
                ("resourceGroupName", resourceGroup),
                ("privateZoneName", $"${{{Id}.name}}"),
                ("virtualNetworkLinkName", NameForChild(AzureNameKind.PrivateDnsVirtualNetworkLink, network.Name, "link")),
                ("location", "global"),
                ("registrationEnabled", false),
                ("virtualNetwork", Yaml.Map(("id", network.IdExpression))),
                ("tags", Yaml.Tags($"{Name}-vnet-link"))));
            // Up to 3.9.2 the first network's link was "<zone>VnetLink". The alias renames it in the state instead of
            // replacing it. It can be on one resource only, and does nothing once no resource has the old name.
            if (network == VirtualNetwork)
            {
                // A network that gets zones of its own later had its link in the shared zone. Azure links a network to one zone
                // of a name only, so that link has to go before this one is created.
                var oldId = IsOwn ? $"{PulumiAzureProgramExtensions.ToPulumiId(ZoneName.Replace('.', '-'))}{network.Id}VnetLink" : $"{Id}VnetLink";
                var options = new Dictionary<string, object?>
                {
                    ["aliases"] = new List<object?> { $"urn:pulumi:${{pulumi.stack}}::${{pulumi.project}}::azure-native:privatedns:VirtualNetworkLink::{oldId}" },
                };
                if (IsOwn) options["deleteBeforeReplace"] = true;
                link["options"] = options;
            }
            program.AddInfraResource(LinkId(network), "azure-native:privatedns:VirtualNetworkLink", link);
        }

        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";
        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";

        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        var stack = ResolveStack(context);
        program.OnCompleted(() => NameForRegion(program, stack, context, defaultName));
        return Task.CompletedTask;
    }

    private List<PulumiPrivateEndpointResource> Endpoints(DistributedApplicationModel model) =>
        [.. model.Resources.OfType<PulumiPrivateEndpointResource>().Where(e => e.DnsZone == this || e.AdditionalDnsZones.Contains(this))];

    private void ThrowIfTheGroupHasTheZone(DistributedApplicationModel model)
    {
        var other = model.Resources.OfType<PulumiPrivateDnsZoneResource>().FirstOrDefault(z => z != this
            && z.ZoneName.Equals(ZoneName, StringComparison.OrdinalIgnoreCase)
            && z.ResourceGroupNameExpression.Equals(ResourceGroupNameExpression, StringComparison.OrdinalIgnoreCase));
        if (other is not null)
            throw new InvalidOperationException(
                $"The private DNS zones '{Name}' and '{other.Name}' have the same Azure name and resource group. Pass another resource group to WithOwnPrivateDnsZones on '{VirtualNetwork.Name}'.");
    }

    private void WarnOfSharedRecords(PipelineStepContext context)
    {
        foreach (var target in Endpoints(context.Model).GroupBy(e => e.Target.IdExpression, StringComparer.OrdinalIgnoreCase))
        {
            var networks = target.Select(e => e.Subnet.Parent).Distinct().ToList();
            if (networks.Count < 2) continue;
            context.Logger.LogWarning(
                "'{Target}' has private endpoints in {Networks}, which share the private DNS zone '{Zone}'. The endpoints write the same record, so only one "
                + "address resolves. If the networks are peered, keep one endpoint and link the zone to the other network with GetOrCreatePrivateDnsZone. "
                + "Otherwise call WithOwnPrivateDnsZones on '{Network}' before its endpoints.",
                target.First().Target.Name, string.Join(" and ", networks.Select(n => $"'{n.Name}'")), ZoneName, networks.Last(n => n != VirtualNetwork).Name);
        }
    }

    /// <summary>
    /// The name of a Container Apps zone holds the region, and <see cref="ZoneName"/> has the one known when the endpoint was added.
    /// When every environment in the zone is in one other region, none of them resolves, and the zone gets the right name. In any
    /// other case, and next to another such zone that could have the name or when something else uses the zone (such as a record
    /// for an environment outside the AppHost), it stays as it is and publishing warns.
    /// </summary>
    private void NameForRegion(PulumiProgram program, PulumiStackResource stack, PipelineStepContext context, string defaultName)
    {
        var endpoints = Endpoints(context.Model);
        if (endpoints.Select(e => e.Target).OfType<IRegionalPrivateEndpointTarget>().FirstOrDefault()?.PrivateDnsZoneSuffix is not { } suffix
            || PropertiesOf(program, Id) is not { } zone || !zone.TryGetValue("privateZoneName", out var name) || !ReferenceEquals(name, defaultName))
            return;

        var targets = endpoints.Select(e => e.Target).Distinct()
            .Select(t => (t.Name, Zone: t is IRegionalPrivateEndpointTarget regional ? regional.FindPrivateDnsZoneName(program, stack) : t.PrivateDnsZoneName))
            .ToList();
        var regions = targets.Select(t => t.Zone).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (regions is [{ } region] && !region.Equals(ZoneName, StringComparison.OrdinalIgnoreCase)
            && !HasOtherZone(program, context.Model, suffix) && !HasOtherUse(program, endpoints))
        {
            zone["privateZoneName"] = region;
            // Azure doesn't move a DNS zone group to another zone.
            foreach (var endpoint in endpoints) endpoint.ReplaceDnsGroupWithZone(program);
            return;
        }

        foreach (var target in targets.Where(t => !ZoneName.Equals(t.Zone, StringComparison.OrdinalIgnoreCase)))
            context.Logger.LogWarning(
                "The private DNS zone '{Zone}' is for one region, and '{Target}' {Problem}, so its name may not resolve. Call WithLocation(\"<region>\") on it before AddPrivateEndpoint.",
                ZoneName, target.Name, target.Zone is null ? "is in one that the AppHost doesn't know" : $"needs '{target.Zone}'");
    }

    /// <summary>Whether there is another zone whose name ends with <paramref name="suffix"/>, or is only known to the deployment.</summary>
    private bool HasOtherZone(PulumiProgram program, DistributedApplicationModel model, string suffix) =>
        model.Resources.OfType<PulumiPrivateDnsZoneResource>().Any(z => z != this && z.ZoneName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        || program.Resources.Any(r => r.Key != Id
            && r.Value is IDictionary<string, object?> definition && definition.TryGetValue("type", out var type)
            && type is string token && token.StartsWith("azure-native:privatedns", StringComparison.Ordinal) && token.EndsWith(":PrivateZone", StringComparison.Ordinal)
            && !(PropertiesOf(program, r.Key)?.TryGetValue("privateZoneName", out var name) == true && name is string text
                && !text.Contains("${", StringComparison.Ordinal) && !text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Whether a resource other than the zone's links and the endpoints' DNS zone groups refers to the zone.</summary>
    private bool HasOtherUse(PulumiProgram program, List<PulumiPrivateEndpointResource> endpoints)
    {
        var own = VirtualNetworks.Select(LinkId).Concat(endpoints.Select(e => $"{e.Id}DnsGroup")).Append(Id).ToHashSet();
        return program.Resources.Any(r => !own.Contains(r.Key) && Uses(r.Value));

        bool Uses(object? value) => value switch
        {
            string text => text.Contains($"${{{Id}.", StringComparison.Ordinal) || text.Contains(ZoneName, StringComparison.OrdinalIgnoreCase),
            IDictionary<string, object?> map => map.Values.Any(Uses),
            IEnumerable<object?> list => list.Any(Uses),
            _ => false,
        };
    }

    private static IDictionary<string, object?>? PropertiesOf(PulumiProgram program, string id) =>
        program.Resources.TryGetValue(id, out var value) && value is IDictionary<string, object?> resource
        && resource.TryGetValue("properties", out var properties) ? properties as IDictionary<string, object?> : null;
}

/// <summary>A private endpoint for a <see cref="IPulumiPrivateEndpointTarget"/> in a subnet, registered in a private DNS zone.</summary>
public sealed class PulumiPrivateEndpointResource(string name, PulumiSubnetResource subnet, IPulumiPrivateEndpointTarget target, PulumiPrivateDnsZoneResource dnsZone)
    : PulumiAzureResource(name), IPulumiAzureResourceWithId
{
    public PulumiSubnetResource Subnet { get; } = subnet;
    public IPulumiPrivateEndpointTarget Target { get; } = target;
    public PulumiPrivateDnsZoneResource DnsZone { get; } = dnsZone;

    /// <summary>Further zones registered in the endpoint's DNS zone group (see <see cref="IPulumiPrivateEndpointTarget.AdditionalPrivateDnsZoneNames"/>).</summary>
    public List<PulumiPrivateDnsZoneResource> AdditionalDnsZones { get; } = [];

    public string IdExpression => $"${{{Id}.id}}";

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
        program.AddInfraResource(Id, "azure-native:network:PrivateEndpoint", Yaml.Resource("azure-native:network:PrivateEndpoint", Yaml.Map(
            ("privateEndpointName", NameFor(AzureNameKind.PrivateEndpoint)),
            ("resourceGroupName", resourceGroup),
            ("location", location),
            ("subnet", Yaml.Map(("id", Subnet.IdExpression))),
            ("privateLinkServiceConnections", new List<object?>
            {
                Yaml.Map(
                    ("name", NameFor(AzureNameKind.PrivateEndpoint, "connection")),
                    ("privateLinkServiceId", Target.IdExpression),
                    ("groupIds", new List<object?> { Target.PrivateLinkGroupId })),
            }),
            ("tags", Yaml.Tags(Name)))));

        program.OnCompleted(() => OrderAfterTargetWrites(program));

        program.AddInfraResource($"{Id}DnsGroup", "azure-native:network:PrivateDnsZoneGroup", Yaml.Resource("azure-native:network:PrivateDnsZoneGroup", Yaml.Map(
            ("resourceGroupName", resourceGroup),
            ("privateEndpointName", $"${{{Id}.name}}"),
            ("privateDnsZoneGroupName", "default"),
            ("privateDnsZoneConfigs", new List<object?>(new[] { DnsZone }.Concat(AdditionalDnsZones).Select(z =>
                (object?)Yaml.Map(("name", z.ZoneName.Replace('.', '_')), ("privateDnsZoneId", z.IdExpression))))))));
        // The endpoint of a network that gets zones of its own later moves to them from the shared ones.
        if (Subnet.Parent.HasOwnPrivateDnsZones) ReplaceDnsGroupWithZone(program);

        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";
        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        return Task.CompletedTask;
    }

    /// <summary>Replaces the DNS zone group, the old one first, instead of updating it when its zones change.</summary>
    internal void ReplaceDnsGroupWithZone(PulumiProgram program)
    {
        if (!program.Resources.TryGetValue($"{Id}DnsGroup", out var value) || value is not IDictionary<string, object?> group) return;
        if (!group.TryGetValue("options", out var o) || o is not IDictionary<string, object?> options)
            group["options"] = options = new Dictionary<string, object?>();
        options.TryAdd("replaceOnChanges", new List<object?> { "privateDnsZoneConfigs" });
        options.TryAdd("deleteBeforeReplace", true);
    }

    /// <summary>
    /// Approving an endpoint updates its target, which Storage, Cosmos DB and Service Bus refuse while another write to the
    /// same account is running. So the endpoint comes after what the target's children create and after its other endpoints.
    /// </summary>
    private void OrderAfterTargetWrites(PulumiProgram program)
    {
        var targetId = Target.IdExpression;
        if (!targetId.StartsWith("${", StringComparison.Ordinal) || !targetId.EndsWith(".id}", StringComparison.Ordinal)) return;
        var account = $"${{{targetId[2..^4]}.name}}";

        var before = new List<string>();
        var endpointsBefore = true;
        foreach (var (name, value) in program.Resources)
        {
            if (name == Id) { endpointsBefore = false; continue; }
            if (value is not IDictionary<string, object?> resource
                || !resource.TryGetValue("properties", out var p) || p is not IDictionary<string, object?> properties) continue;
            var isChild = new[] { "accountName", "namespaceName", "vaultName", "serverName", "clusterName", "resourceName", "registryName" }.Any(k => properties.TryGetValue(k, out var v) && v as string == account);
            var isEarlierEndpoint = endpointsBefore && resource.TryGetValue("type", out var t) && t as string == "azure-native:network:PrivateEndpoint"
                && properties.TryGetValue("privateLinkServiceConnections", out var c) && c is IList<object?> { Count: > 0 } connections
                && connections[0] is IDictionary<string, object?> connection
                && connection.TryGetValue("privateLinkServiceId", out var id) && id as string == targetId;
            if (isChild || isEarlierEndpoint) before.Add(name);
        }
        program.OrderAfter(Id, before);
    }
}

/// <summary>An existing/other Azure resource id exposed as a private endpoint target (for resources without their own integration).</summary>
public sealed class PulumiPrivateLinkTargetResource(string name, string resourceIdExpression, string privateLinkGroupId, string privateDnsZoneName)
    : Resource(name), IPulumiPrivateEndpointTarget
{
    public string IdExpression { get; } = resourceIdExpression;
    public string PrivateLinkGroupId { get; } = privateLinkGroupId;
    public string PrivateDnsZoneName { get; } = privateDnsZoneName;
}

/// <summary>A network security perimeter with a profile (<c>defaultProfile</c>, or one of its own on an existing perimeter), access rules and resource associations.</summary>
public sealed class PulumiNetworkSecurityPerimeterResource(string name) : PulumiAzureResource(name), IPulumiAzureResourceWithId, IPulumiExistingResource
{
    /// <summary>Name of an existing network security perimeter (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, it is looked up instead of created.</summary>
    public string? ExistingPerimeterName { get; internal set; }

    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingPerimeterName = name;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    public List<AzureNspAccessRule> AccessRules { get; } = [];

    /// <summary>The Pulumi ids of the access rules in the last generated program.</summary>
    internal List<string> AccessRuleIds { get; } = [];

    public List<(IPulumiAzureResourceWithId Target, NetworkSecurityPerimeterAssociationAccessMode AccessMode, string AssociationName)> Associations { get; } = [];

    public string IdExpression => $"${{{Id}.id}}";

    internal string AssociationResourceName(string associationName) => $"{Id}{PulumiAzureProgramExtensions.ToPulumiId(associationName)}";

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
        if (ExistingPerimeterName is { } existing)
            AddExistingLookup(program, Id, "azure-native:network:getNetworkSecurityPerimeter", "network security perimeter",
                new() { ["resourceGroupName"] = resourceGroup, ["networkSecurityPerimeterName"] = existing });
        else
            program.AddInfraResource(Id, "azure-native:network:NetworkSecurityPerimeter", Yaml.Resource("azure-native:network:NetworkSecurityPerimeter", Yaml.Map(
                ("networkSecurityPerimeterName", NameFor(AzureNameKind.NetworkSecurityPerimeter)),
                ("resourceGroupName", resourceGroup),
                ("location", location),
                ("tags", Yaml.Tags(Name)))));

        var profileId = $"{Id}Profile";
        program.AddInfraResource(profileId, "azure-native:network:NspProfile", Yaml.Resource("azure-native:network:NspProfile", Yaml.Map(
            ("resourceGroupName", resourceGroup),
            ("networkSecurityPerimeterName", $"${{{Id}.name}}"),
            // An existing perimeter has profiles of its own, usually a defaultProfile, which other resources may use. The
            // deployment makes its own beside them.
            ("profileName", ExistingPerimeterName is null ? "defaultProfile" : NameFor(AzureNameKind.NetworkSecurityPerimeter, "profile")))));

        AccessRuleIds.Clear();
        foreach (var rule in AccessRules)
        {
            var props = Yaml.Map(
                ("resourceGroupName", resourceGroup),
                ("networkSecurityPerimeterName", $"${{{Id}.name}}"),
                ("profileName", $"${{{profileId}.name}}"),
                ("accessRuleName", rule.Name),
                ("direction", rule.Direction.ToString()));
            if (rule.AddressPrefixes.Count > 0) props["addressPrefixes"] = rule.AddressPrefixes.Cast<object?>().ToList();
            if (rule.FullyQualifiedDomainNames.Count > 0) props["fullyQualifiedDomainNames"] = rule.FullyQualifiedDomainNames.Cast<object?>().ToList();
            if (rule.ServiceTags.Count > 0) props["serviceTags"] = rule.ServiceTags.Cast<object?>().ToList();
            if (rule.Subscriptions.Count > 0)
                props["subscriptions"] = rule.Subscriptions
                    .Select(s => (object?)Yaml.Map(("id", s.StartsWith("/subscriptions/", StringComparison.OrdinalIgnoreCase) ? s : $"/subscriptions/{s}"))).ToList();

            var ruleId = profileId + PulumiAzureProgramExtensions.ToPulumiId(rule.Name);
            AccessRuleIds.Add(ruleId);
            program.AddInfraResource(ruleId, "azure-native:network:NspAccessRule",
                Yaml.Resource("azure-native:network:NspAccessRule", props));
        }

        foreach (var (target, mode, associationName) in Associations)
        {
            // The association references the target by program name, which only resolves within one stack.
            if (target is PulumiAzureResource { Stack: { } targetStack } && Stack is { } stack && targetStack != stack)
                throw new InvalidOperationException(
                    $"'{target.Name}' and its network security perimeter '{Name}' must be bound to the same Pulumi stack (call WithPulumiStack on both).");

            var associationId = AssociationResourceName(associationName);
            program.AddInfraResource(associationId, "azure-native:network:NspAssociation", Yaml.Resource("azure-native:network:NspAssociation", Yaml.Map(
                ("resourceGroupName", resourceGroup),
                ("networkSecurityPerimeterName", $"${{{Id}.name}}"),
                ("associationName", associationName),
                ("accessMode", mode.ToString()),
                ("privateLinkResource", Yaml.Map(("id", target.IdExpression))),
                ("profile", Yaml.Map(("id", $"${{{profileId}.id}}"))))));
        }

        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";
        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        return Task.CompletedTask;
    }
}
