using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.Storage;

namespace Sheridan.Aspire.Pulumi.Azure.Sql;

/// <summary>
/// The database role scripts of a server with a private endpoint can't connect from outside, so, like the official
/// integration, they run in a container in a subnet of the endpoint's virtual network. That takes a subnet delegated to
/// Azure Container Instances and a storage account reachable from it through a private endpoint for files.
/// </summary>
internal sealed class SqlPrivateScriptNetwork
{
    private const string ContainerInstances = "Microsoft.ContainerInstance/containerGroups";

    private SqlPrivateScriptNetwork(PulumiSubnetResource subnet, AzureStorageResource storage, List<PulumiPrivateEndpointResource> endpoints)
    {
        Subnet = subnet;
        Storage = storage;
        Endpoints = endpoints;
    }

    private PulumiSubnetResource Subnet { get; }
    private AzureStorageResource Storage { get; }
    private List<PulumiPrivateEndpointResource> Endpoints { get; }

    internal string SubnetId => Subnet.IdExpression;
    internal string? Location => Subnet.Parent.Location;
    internal string StorageId => ((IPulumiAzureResourceWithId)Storage).IdExpression;
    // "${account.id}" to "${account.name}", for a new account and an existing one alike.
    internal string StorageName => StorageId[..^".id}".Length] + ".name}";

    /// <summary>The program resources a script waits for: the endpoints, their DNS records and the zones' network links.</summary>
    internal IEnumerable<string> DependsOn => Endpoints.SelectMany(e => new[] { e.Id, $"{e.Id}DnsGroup" }
        .Concat(e.AdditionalDnsZones.Prepend(e.DnsZone).Select(z => z.LinkId(e.Subnet.Parent))));

    /// <summary>Adds what the scripts of <paramref name="server"/> need to the app model, if it has a private endpoint and an app uses it.</summary>
    internal static void Prepare(IDistributedApplicationBuilder app, DistributedApplicationModel model, AzureSqlServerResource server)
    {
        if (server.ScriptNetwork is not null || server.ExistingServerName is not null) return;
        // With endpoints in several networks, the one in the chosen subnet's network counts.
        var endpoint = model.Resources.OfType<PulumiPrivateEndpointResource>().Where(e => ReferenceEquals(e.Target, server))
            .OrderByDescending(e => e.Subnet.Parent == server.ScriptSubnet?.Parent).FirstOrDefault();
        if (endpoint is null) return;
        // Without a referencing app there is no script.
        if (!model.GetComputeResources().Any(c => c.Annotations.OfType<ResourceRelationshipAnnotation>()
            .Any(a => a.Resource == server || server.Databases.Contains(a.Resource))))
            return;

        var network = endpoint.Subnet.Parent;
        // The program refers to the subnet, the storage account and their endpoints, so they all have to be in one stack.
        var stacks = new[] { server.Stack, network.Stack, server.ScriptSubnet?.Parent.Stack, server.ScriptStorage?.Stack };
        if (stacks.OfType<PulumiStackResource>().Distinct().Count() > 1)
            throw new InvalidOperationException(
                $"'{server.Name}', its private endpoint's virtual network and its deployment script subnet and storage must be bound to the same Pulumi stack.");

        // The subnets an existing network already has are unknown here, so no range can be picked in it.
        if (server.ScriptSubnet is null && network.ExistingNetworkName is not null)
            throw new InvalidOperationException(
                $"'{network.Name}' is an existing virtual network, so no subnet is added automatically for the deployment script of '{server.Name}': " +
                "it could overlap one the network already has. Add a subnet with a free range and pass it to WithAdminDeploymentScriptSubnet.");
        var subnet = server.ScriptSubnet ?? AddSubnet(app, server, network);
        if (model.Resources.OfType<PulumiPrivateEndpointResource>().Any(e => e.Subnet == subnet))
            throw new InvalidOperationException(
                $"Subnet '{subnet.Name}' holds private endpoints, so the deployment script of '{server.Name}' can't run in it. Pass another to WithAdminDeploymentScriptSubnet.");
        if (subnet.Parent != network)
            throw new InvalidOperationException(
                $"The deployment script subnet of '{server.Name}' must be in '{network.Name}', the virtual network of its private endpoint.");
        if (subnet.Delegations.Any(d => !d.ServiceName.Equals(ContainerInstances, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                $"Subnet '{subnet.Name}' is delegated to another service, so the deployment script of '{server.Name}' can't run in it.");
        app.CreateResourceBuilder(subnet).WithServiceDelegation(ContainerInstances);

        var storage = server.ScriptStorage;
        if (storage is null)
        {
            storage = app.AddPulumiAzureStorage(ScriptStorageName(server.Name), app.CreateResourceBuilder(server.ResourceGroup!))
                .ExcludeFromManifest().Resource;
            storage.Stack = server.Stack;
            storage.Location = network.Location ?? server.Location;
            if (server.ExistingResourceGroup is { } storageGroup) storage.UseResourceGroupOfExisting(storageGroup);
        }
        if (storage.ExistingAccountName is null)
            app.CreateResourceBuilder(storage).ConfigureInfrastructure(infra => infra.StorageAccount.Set("allowSharedKeyAccess", true));

        // Another server with the same storage account and virtual network has the endpoint already.
        var filesEndpoint = model.Resources.OfType<PulumiPrivateEndpointResource>()
                .FirstOrDefault(e => e.Target is StorageFiles f && f.Parent == storage && e.Subnet.Parent == network)
            ?? app.CreateResourceBuilder(endpoint.Subnet).AddPrivateEndpoint(app.CreateResourceBuilder(new StorageFiles(storage))).Resource;
        server.ScriptNetwork = new(subnet, storage, [endpoint, filesEndpoint]);
    }

    // Short, so that the endpoint's name fits, and still different for servers whose names only differ at the end.
    private static string ScriptStorageName(string server) => server.Length <= 10
        ? $"{server}-store"
        : $"{server[..5].TrimEnd('-')}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(server)))[..4].ToLowerInvariant()}-store";

    private static PulumiSubnetResource AddSubnet(IDistributedApplicationBuilder app, AzureSqlServerResource server,
        PulumiVirtualNetworkResource network)
    {
        var prefix = FreePrefix(network.AddressPrefix, network.Subnets.Select(s => s.AddressPrefix))
            ?? throw new InvalidOperationException(
                $"'{network.Name}' has no free /29 for the deployment script of '{server.Name}'. Add a subnet and pass it to WithAdminDeploymentScriptSubnet.");
        var securityGroup = app.AddPulumiNetworkSecurityGroup($"{server.Name}-nsg", app.CreateResourceBuilder(network.ResourceGroup!))
            .WithSecurityRule(Allow443("allow-outbound-443-AzureActiveDirectory", 100, "AzureActiveDirectory"))
            .WithSecurityRule(Allow443("allow-outbound-443-Sql", 200, "Sql"));
        securityGroup.Resource.Stack = network.Stack;
        securityGroup.Resource.Location = network.Location;
        return app.CreateResourceBuilder(network).AddSubnet($"{server.Name}-aci-subnet", prefix)
            .WithNetworkSecurityGroup(securityGroup)
            .Resource;

        static AzureSecurityRule Allow443(string name, int priority, string destination) => new()
        {
            Name = name,
            Priority = priority,
            Direction = SecurityRuleDirection.Outbound,
            Access = SecurityRuleAccess.Allow,
            Protocol = SecurityRuleProtocol.Tcp,
            DestinationAddressPrefix = destination,
            DestinationPortRange = "443",
        };
    }

    /// <summary>The highest /29 of an IPv4 address space that overlaps none of the used prefixes, or null.</summary>
    internal static string? FreePrefix(string addressSpace, IEnumerable<string> used)
    {
        const long size = 8;
        if (Range(addressSpace) is not { } space) return null;
        var taken = used.Select(Range).OfType<(long Start, long End)>().ToList();
        for (var start = space.End - size; start >= space.Start;)
        {
            var overlap = taken.Where(t => t.Start < start + size && start < t.End).ToList();
            if (overlap.Count == 0)
                return $"{start >> 24}.{(start >> 16) & 255}.{(start >> 8) & 255}.{start & 255}/29";
            start = (overlap.Min(t => t.Start) - size) & ~(size - 1);
        }
        return null;

        static (long Start, long End)? Range(string cidr)
        {
            var parts = cidr.Split('/');
            if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var address) || address.AddressFamily != AddressFamily.InterNetwork
                || !int.TryParse(parts[1], out var bits) || bits is < 0 or > 32)
                return null;
            var length = 1L << (32 - bits);
            var start = address.GetAddressBytes().Aggregate(0L, (value, b) => (value << 8) | b) & ~(length - 1);
            return (start, start + length);
        }
    }

    /// <summary>The files sub-resource of the script storage, as a private endpoint target. It isn't added to the model.</summary>
    private sealed class StorageFiles(AzureStorageResource storage)
        : Resource($"{storage.Name}-files"), IResourceWithParent<AzureStorageResource>, IPulumiPrivateEndpointTarget
    {
        public AzureStorageResource Parent => storage;
        public string IdExpression => ((IPulumiAzureResourceWithId)storage).IdExpression;
        public string PrivateLinkGroupId => "file";
        public string PrivateDnsZoneName => "privatelink.file.core.windows.net";
    }
}
