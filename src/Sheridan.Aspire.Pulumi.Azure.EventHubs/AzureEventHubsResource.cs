using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Network;
using PulumiExpr = Sheridan.Aspire.Pulumi.Provisioning.PulumiExpr;

namespace Sheridan.Aspire.Pulumi.Azure.EventHubs;

/// <summary>
/// An Azure Event Hubs namespace provisioned by Pulumi (azure-native), mirroring Aspire.Hosting.Azure.EventHubs's Bicep:
/// a Standard namespace with local (shared key) auth disabled, plus the event hubs and consumer groups added to the builder.
/// Compute environments hosting an app that references the namespace (or one of its hubs / consumer groups) are granted
/// Azure Event Hubs Data Owner by default (override with WithRoleAssignments).
/// </summary>
public sealed class AzureEventHubsResource(string name) : PulumiAzureResource(name), IResourceWithConnectionString, IPulumiPrivateEndpointTarget, IPulumiFunctionsBindingSource, IPulumiExistingResource, IPulumiRunAsExistingResource
{
    string IPulumiRunAsExistingResource.RunAsExistingDomain => "servicebus.windows.net";
    string? IPulumiRunAsExistingResource.RunAsExistingConflict => Emulator is null ? null : "it is configured to run as an emulator.";

    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingNamespaceName = name;
        ExistingResourceGroupspaceResourceGroup = resourceGroupName;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    string IPulumiPrivateEndpointTarget.PrivateLinkGroupId => "namespace";
    string IPulumiPrivateEndpointTarget.PrivateDnsZoneName => "privatelink.servicebus.windows.net";
    string IPulumiAzureResourceWithId.IdExpression => $"${{{Id}.id}}";
    internal static readonly AzureEventHubsRole[] DefaultRoles = [AzureEventHubsRole.AzureEventHubsDataOwner];

    /// <summary>Namespace SKU (default Standard, as in the official integration).</summary>
    public string Sku { get; set; } = "Standard";

    public List<AzureEventHubResource> Hubs { get; } = [];

    /// <summary>Name of an existing namespace (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, the namespace itself is not created.</summary>
    public string? ExistingNamespaceName { get; internal set; }

    /// <summary>Resource group of the existing namespace (set by <c>AsExisting</c>); null means the resource group configured for this resource.</summary>
    public string? ExistingResourceGroupspaceResourceGroup { get; internal set; }

    internal PulumiOutputReference OutputRef(string suffix) =>
        Output(suffix);

    /// <summary>The namespace's Service Bus endpoint, e.g. <c>https://ns.servicebus.windows.net:443/</c>.</summary>
    public PulumiOutputReference EventHubsEndpoint => OutputRef("EventHubsEndpoint");
    /// <summary>The namespace host name, e.g. <c>ns.servicebus.windows.net</c>.</summary>
    public PulumiOutputReference EventHubsHostName => OutputRef("EventHubsHostName");
    public PulumiOutputReference NameOutput => OutputRef("Name");

    /// <summary>The local emulator that replaces this namespace in run mode (see <c>RunAsEmulator</c>).</summary>
    public AzureEventHubsEmulatorResource? Emulator { get; internal set; }

    /// <summary>Whether the namespace runs as a local emulator instead of in Azure.</summary>
    public bool IsEmulator => Emulator is not null;

    /// <summary>
    /// The bare endpoint, as upstream: the client takes a value without ';' as the namespace, and adds its own credential.
    /// With the emulator, its shared-key connection string.
    /// </summary>
    public ReferenceExpression ConnectionStringExpression => Emulator is { } emulator
        ? emulator.ConnectionString
        : RunAsExistingHost is { } host
        ? ReferenceExpression.Create($"https://{host}:443/")
        : ReferenceExpression.Create($"{EventHubsEndpoint}");

    // The clients of the Aspire Event Hubs integration, which each read their own section.
    private static readonly string[] s_clients = ["EventHubProducerClient", "EventHubConsumerClient", "EventProcessorClient", "PartitionReceiver", "EventHubBufferedProducerClient"];

    void IPulumiFunctionsBindingSource.ApplyFunctionsConfiguration(IDictionary<string, object> target, string connectionName) =>
        ApplyFunctionsConfiguration(target, connectionName);

    internal void ApplyFunctionsConfiguration(IDictionary<string, object> target, string connectionName, string? hub = null, string? consumerGroup = null)
    {
        // The emulator takes a connection string with its shared key; Azure an endpoint and the app's identity.
        object value = Emulator is null && RunAsExistingHost is null ? EventHubsEndpoint : ConnectionStringExpression;
        target[Emulator is null ? connectionName + "__fullyQualifiedNamespace" : connectionName] = value;
        foreach (var client in s_clients)
        {
            var section = $"Aspire__Azure__Messaging__EventHubs__{client}__{connectionName}__";
            target[section + (Emulator is null ? "FullyQualifiedNamespace" : "ConnectionString")] = value;
            if (hub is not null) target[section + "EventHubName"] = hub;
            if (consumerGroup is not null) target[section + "ConsumerGroup"] = consumerGroup;
        }
    }

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string rg, string location)
    {
        if (ExistingNamespaceName is { } existing)
        {
            RequireExistingResourceGroup("Event Hubs namespace");
            // A group given to AsExisting wins, and the children live in it too.
            rg = ExistingResourceGroupspaceResourceGroup ?? rg;
            // The lookup variable shares the namespace's id, so ${id}.name / .id resolve as for a created namespace.
            program.Variables[Id] = PulumiExpr.Invoke("azure-native:eventhub:getNamespace",
                new Dictionary<string, object?> { ["resourceGroupName"] = rg, ["namespaceName"] = existing });
        }
        else
        // Named by the naming layer ({project}-{resource}-{stack}, normalised for EventHubsNamespace); override with WithAzureName.
        program.Resources[Id] = new Dictionary<string, object?>
        {
            ["type"] = "azure-native:eventhub:Namespace",
            ["properties"] = new Dictionary<string, object?>
            {
                ["namespaceName"] = NameFor(AzureNameKind.EventHubsNamespace),
                ["resourceGroupName"] = rg,
                ["location"] = location,
                ["disableLocalAuth"] = true,
                ["publicNetworkAccess"] = IsSecuredByPerimeter ? "SecuredByPerimeter" : context.Model.HasPrivateEndpoint(this) ? "Disabled" : "Enabled",
                ["sku"] = new Dictionary<string, object?> { ["name"] = Sku },
                ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = Name },
            },
        };

        foreach (var hub in Hubs)
        {
            using var hubScope = program.BeginResource(hub);
            var props = new Dictionary<string, object?>
            {
                ["resourceGroupName"] = rg,
                ["namespaceName"] = $"${{{Id}.name}}",
                ["eventHubName"] = hub.HubName,
            };
            if (hub.PartitionCount is { } pc) props["partitionCount"] = pc;
            // Azure keeps a hub's events for 7 days unless told otherwise, and Basic allows 1.
            if (ExistingNamespaceName is null && Sku.Equals("Basic", StringComparison.OrdinalIgnoreCase)) props["messageRetentionInDays"] = 1;
            program.Resources[$"{Id}{hub.Id}"] = new Dictionary<string, object?> { ["type"] = "azure-native:eventhub:EventHub", ["properties"] = props };

            foreach (var cg in hub.ConsumerGroups)
            {
                using var cgScope = program.BeginResource(cg);
                program.Resources[$"{Id}{hub.Id}{cg.Id}"] = new Dictionary<string, object?>
                {
                    ["type"] = "azure-native:eventhub:ConsumerGroup",
                    ["properties"] = new Dictionary<string, object?>
                    {
                        ["resourceGroupName"] = rg,
                        ["namespaceName"] = $"${{{Id}.name}}",
                        ["eventHubName"] = $"${{{Id}{hub.Id}.name}}",
                        ["consumerGroupName"] = cg.ConsumerGroupName,
                    },
                };
            }
        }

        program.Outputs[$"{Id}EventHubsEndpoint"] = $"${{{Id}.serviceBusEndpoint}}";
        // split(replace(endpoint, 'https://', ''), ':')[0], expressed with Pulumi YAML functions.
        program.Outputs[$"{Id}EventHubsHostName"] = PulumiExpr.Select(0,
            PulumiExpr.Split(":", PulumiExpr.Select(1, PulumiExpr.Split("//", $"${{{Id}.serviceBusEndpoint}}"))));
        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";

        AddRoleAssignments(program, context);
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        if (ExistingNamespaceName is null)
            program.RequireSkuForPrivateEndpoint(context.Model, this, Id, sku => !sku.Equals("Basic", StringComparison.OrdinalIgnoreCase), "a Standard or Premium Event Hubs namespace");
        return Task.CompletedTask;
    }

    private bool IsReferencedBy(IResource consumer)
    {
        var referenced = consumer.Annotations.OfType<ResourceRelationshipAnnotation>().Select(a => a.Resource).ToList();
        return referenced.Contains(this)
            || Hubs.Any(h => referenced.Contains(h) || h.ConsumerGroups.Any(referenced.Contains));
    }

    /// <summary>Grants each compute environment hosting a referencing app its roles on the namespace.</summary>
    private void AddRoleAssignments(PulumiProgram program, PipelineStepContext ctx)
    {
        var grants = new Dictionary<IPulumiManagedIdentityResource, HashSet<AzureEventHubsRole>>();
        foreach (var consumer in ctx.Model.GetComputeResources())
        {
            var custom = consumer.Annotations.OfType<AzureEventHubsRoleAnnotation>().Where(a => a.Target == this).ToList();
            // Explicit WithRoleAssignments applies on its own (as upstream); the default roles need a reference.
            if (custom.Count == 0 && !IsReferencedBy(consumer)) continue;
            IEnumerable<AzureEventHubsRole> roles = custom.Count > 0 ? custom.SelectMany(a => a.Roles) : DefaultRoles;
            foreach (var env in consumer.GetManagedIdentities(this))
            {
                if (!grants.TryGetValue(env, out var set)) grants[env] = set = [];
                set.UnionWith(roles);
            }
        }

        foreach (var (env, roles) in grants)
        {
            var envId = PulumiAzureProgramExtensions.ToPulumiId(env.Name);
            foreach (var role in roles)
                program.AddRoleAssignment($"{Id}{envId}{role}", env.PrincipalIdExpression,
                    AzureEventHubsRoles.RoleDefinitionId(role), $"${{{Id}.id}}");
        }
    }
}

/// <summary>An event hub in an <see cref="AzureEventHubsResource"/> (connection string = <c>Endpoint={endpoint};EntityPath={hub}</c>).</summary>
public sealed class AzureEventHubResource(string name, string hubName, AzureEventHubsResource parent) : Resource(name), IResourceWithConnectionString, IResourceWithParent<AzureEventHubsResource>, IPulumiFunctionsBindingSource
{
    public AzureEventHubsResource Parent { get; } = parent;
    public string HubName { get; set; } = hubName;
    /// <summary>Number of partitions (service default when null).</summary>
    public long? PartitionCount { get; set; }
    public List<AzureEventHubConsumerGroupResource> ConsumerGroups { get; } = [];
    internal string Id => PulumiAzureProgramExtensions.ToPulumiId(Name);

    void IPulumiFunctionsBindingSource.ApplyFunctionsConfiguration(IDictionary<string, object> target, string connectionName) =>
        Parent.ApplyFunctionsConfiguration(target, connectionName, HubName);

    public ReferenceExpression ConnectionStringExpression => Parent.Emulator is { } emulator
        ? ReferenceExpression.Create($"{emulator.ConnectionString};EntityPath={HubName}")
        : ReferenceExpression.Create($"Endpoint={Parent.ConnectionStringExpression};EntityPath={HubName}");
}

/// <summary>A consumer group of an event hub (connection string = hub connection string + <c>;ConsumerGroup=</c>).</summary>
public sealed class AzureEventHubConsumerGroupResource(string name, string consumerGroupName, AzureEventHubResource parent) : Resource(name), IResourceWithConnectionString, IResourceWithParent<AzureEventHubResource>, IPulumiFunctionsBindingSource
{
    public AzureEventHubResource Parent { get; } = parent;
    public string ConsumerGroupName { get; } = consumerGroupName;
    internal string Id => PulumiAzureProgramExtensions.ToPulumiId(Name);

    void IPulumiFunctionsBindingSource.ApplyFunctionsConfiguration(IDictionary<string, object> target, string connectionName) =>
        Parent.Parent.ApplyFunctionsConfiguration(target, connectionName, Parent.HubName, ConsumerGroupName);

    public ReferenceExpression ConnectionStringExpression =>
        ReferenceExpression.Create($"{Parent.ConnectionStringExpression};ConsumerGroup={ConsumerGroupName}");
}

/// <summary>Roles the annotated resource's identity should get on a namespace (replaces the default).</summary>
internal sealed class AzureEventHubsRoleAnnotation(AzureEventHubsResource target, AzureEventHubsRole[] roles) : IPulumiStackDependencyAnnotation
{
    IResource IPulumiStackDependencyAnnotation.Dependency => Target;

    public AzureEventHubsResource Target { get; } = target;
    public AzureEventHubsRole[] Roles { get; } = roles;
}
