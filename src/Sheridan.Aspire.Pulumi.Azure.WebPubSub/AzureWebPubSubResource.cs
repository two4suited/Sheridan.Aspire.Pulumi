using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.Base;
using PulumiExpr = Sheridan.Aspire.Pulumi.Provisioning.PulumiExpr;
using Sheridan.Aspire.Pulumi.Azure.Network;

namespace Sheridan.Aspire.Pulumi.Azure.WebPubSub;

/// <summary>
/// An Azure Web PubSub service provisioned by Pulumi (azure-native), mirroring Aspire.Hosting.Azure.WebPubSub's Bicep:
/// a Free_F1 (capacity 1) service with local auth disabled, plus the hubs (and their event handlers) added to the builder.
/// Compute environments hosting an app that references the service (or one of its hubs) are granted
/// Web PubSub Service Owner by default (override with WithRoleAssignments).
/// </summary>
public sealed class AzureWebPubSubResource(string name) : PulumiAzureResource(name), IResourceWithConnectionString, IPulumiPrivateEndpointTarget, IPulumiExistingResource, IPulumiRunAsExistingResource
{
    string IPulumiRunAsExistingResource.RunAsExistingDomain => "webpubsub.azure.com";
    string? IPulumiRunAsExistingResource.RunAsExistingConflict => Emulator is null ? null : "it is configured to run as an emulator.";

    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingServiceName = name;
        ExistingServiceResourceGroup = resourceGroupName;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    string IPulumiAzureResourceWithId.IdExpression => $"${{{Id}.id}}";
    string IPulumiPrivateEndpointTarget.PrivateLinkGroupId => "webpubsub";
    string IPulumiPrivateEndpointTarget.PrivateDnsZoneName => "privatelink.webpubsub.azure.com";
    internal static readonly AzureWebPubSubRole[] DefaultRoles = [AzureWebPubSubRole.WebPubSubServiceOwner];

    /// <summary>SKU name (default Free_F1, as in the official integration).</summary>
    /// <remarks>Reads <c>Free_F1</c> until set, although a service with a private endpoint, which the free tier lacks, is then created as <c>Standard_S1</c>.</remarks>
    public string Sku
    {
        get => _sku ?? "Free_F1";
        set => _sku = value;
    }
    private string? _sku;
    /// <summary>SKU capacity / unit count (default 1).</summary>
    public int Capacity { get; set; } = 1;

    public List<AzureWebPubSubHubResource> Hubs { get; } = [];

    /// <summary>Name of an existing service (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, the service itself is not created.</summary>
    public string? ExistingServiceName { get; internal set; }

    /// <summary>Resource group of the existing service (set by <c>AsExisting</c>); null means the resource group configured for this resource.</summary>
    public string? ExistingServiceResourceGroup { get; internal set; }

    internal PulumiOutputReference OutputRef(string suffix) =>
        Output(suffix);

    /// <summary>The service endpoint, e.g. <c>https://svc.webpubsub.azure.com</c>.</summary>
    public PulumiOutputReference Endpoint => OutputRef("Endpoint");
    public PulumiOutputReference NameOutput => OutputRef("Name");

    /// <summary>The local emulator that replaces this service in run mode (see <c>RunAsEmulator</c>).</summary>
    public AzureWebPubSubEmulatorResource? Emulator { get; internal set; }

    /// <summary>Whether the service runs as a local emulator instead of in Azure.</summary>
    public bool IsEmulator => Emulator is not null;

    public ReferenceExpression ConnectionStringExpression => Emulator is { } emulator
        ? ReferenceExpression.Create($"Endpoint={emulator.Url};AccessKey={AzureWebPubSubEmulatorResource.AccessKey};Version=1.0")
        : RunAsExistingHost is { } host
        ? ReferenceExpression.Create($"Endpoint=https://{host}")
        : ReferenceExpression.Create($"Endpoint={Endpoint}");

    protected override async Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string rg, string location)
    {
        if (ExistingServiceName is { } existing)
        {
            RequireExistingResourceGroup("Web PubSub service");
            // A group given to AsExisting wins, and the children live in it too.
            rg = ExistingServiceResourceGroup ?? rg;
            // The lookup variable shares the service's id, so ${id}.name / .id resolve as for a created service.
            program.Variables[Id] = PulumiExpr.Invoke("azure-native:webpubsub:getWebPubSub",
                new Dictionary<string, object?> { ["resourceGroupName"] = rg, ["resourceName"] = existing });
        }
        else
        // Named by the naming layer ({project}-{resource}-{stack}, normalised for WebPubSubService); override with WithAzureName.
        program.Resources[Id] = new Dictionary<string, object?>
        {
            ["type"] = "azure-native:webpubsub:WebPubSub",
            ["properties"] = new Dictionary<string, object?>
            {
                ["resourceName"] = NameFor(AzureNameKind.WebPubSubService),
                ["resourceGroupName"] = rg,
                ["location"] = location,
                ["disableLocalAuth"] = true,
                ["sku"] = new Dictionary<string, object?> { ["name"] = _sku ?? (context.Model.HasPrivateEndpoint(this) ? "Standard_S1" : "Free_F1"), ["capacity"] = Capacity },
                ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = Name },
            },
        };

        var stack = ResolveStack(context);
        foreach (var hub in Hubs)
        {
            using var hubScope = program.BeginResource(hub);
            await AddHubAsync(program, hub, stack, rg, context.Model, context.CancellationToken).ConfigureAwait(false);
        }

        // 'https://${wps.properties.hostName}'
        program.Outputs[$"{Id}Endpoint"] = $"https://${{{Id}.hostName}}";
        if (ExistingServiceName is null && context.Model.HasPrivateEndpoint(this))
            ((IDictionary<string, object?>)((IDictionary<string, object?>)program.Resources[Id]!)["properties"]!)["publicNetworkAccess"] = "Disabled";

        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";

        AddRoleAssignments(program, context);
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        if (ExistingServiceName is null)
            program.RequireSkuForPrivateEndpoint(context.Model, this, Id, sku => !sku.StartsWith("Free", StringComparison.OrdinalIgnoreCase), "a Standard or Premium Web PubSub service");
    }

    /// <summary>
    /// Adds a hub as its own resource. It reads the apps its handler URLs point at, never the other way round (apps only
    /// use the service endpoint and hub name), so Pulumi creates it after them and the provision pass leaves it out.
    /// </summary>
    private async Task AddHubAsync(PulumiProgram program, AzureWebPubSubHubResource hub, PulumiStackResource stack, string rg,
        DistributedApplicationModel model, CancellationToken cancellationToken)
    {
        var urls = new EventHandlerUrlResolver(hub, stack, program, model, cancellationToken);
        var props = new Dictionary<string, object?>();
        if (hub.EventHandlers.Count > 0)
        {
            var handlers = new List<object?>();
            foreach (var h in hub.EventHandlers)
            {
                var handler = new Dictionary<string, object?>();
                // An output of this stack may be declared by a contributor that has not run yet.
                if (urls.ReadsOwnOutput(h.UrlTemplate))
                    program.OnCompleted(() => handler["urlTemplate"] = urls.ResolveAsync(h.UrlTemplate).GetAwaiter().GetResult());
                else
                    handler["urlTemplate"] = await urls.ResolveAsync(h.UrlTemplate).ConfigureAwait(false);
                if (h.UserEventPattern is not null) handler["userEventPattern"] = h.UserEventPattern;
                if (h.Auth is { } auth)
                {
                    var settings = new Dictionary<string, object?> { ["type"] = auth.AuthType.ToString() };
                    if (auth.ManagedIdentityResource is { } audience) settings["managedIdentity"] = new Dictionary<string, object?> { ["resource"] = audience };
                    handler["auth"] = settings;
                }
                if (h.SystemEvents is { Length: > 0 }) handler["systemEvents"] = h.SystemEvents.Cast<object?>().ToList();
                handlers.Add(handler);
            }
            props["eventHandlers"] = handlers;
        }
        program.Resources[$"{Id}{hub.Id}"] = new Dictionary<string, object?>
        {
            ["type"] = "azure-native:webpubsub:WebPubSubHub",
            ["properties"] = new Dictionary<string, object?>
            {
                ["resourceGroupName"] = rg,
                ["resourceName"] = $"${{{Id}.name}}",
                ["hubName"] = hub.HubName,
                ["properties"] = props,
            },
        };
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(hub, program);
    }

    private bool IsReferencedBy(IResource consumer)
    {
        var referenced = consumer.Annotations.OfType<ResourceRelationshipAnnotation>().Select(a => a.Resource).ToList();
        return referenced.Contains(this) || Hubs.Any(h => referenced.Contains(h));
    }

    /// <summary>Grants each compute environment hosting a referencing app its roles on the service.</summary>
    private void AddRoleAssignments(PulumiProgram program, PipelineStepContext ctx)
    {
        var grants = new Dictionary<IPulumiManagedIdentityResource, HashSet<AzureWebPubSubRole>>();
        foreach (var consumer in ctx.Model.GetComputeResources())
        {
            var custom = consumer.Annotations.OfType<AzureWebPubSubRoleAnnotation>().Where(a => a.Target == this).ToList();
            // Explicit WithRoleAssignments applies on its own (as upstream); the default roles need a reference.
            if (custom.Count == 0 && !IsReferencedBy(consumer)) continue;
            IEnumerable<AzureWebPubSubRole> roles = custom.Count > 0 ? custom.SelectMany(a => a.Roles) : DefaultRoles;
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
                    AzureWebPubSubRoles.RoleDefinitionId(role), $"${{{Id}.id}}");
        }
    }
}

/// <summary>An event handler of a hub (upstream <c>WebPubSubEventHandler</c>).</summary>
public sealed record AzureWebPubSubEventHandler(
    ReferenceExpression UrlTemplate, string? UserEventPattern, string[]? SystemEvents, AzureWebPubSubUpstreamAuthSettings? Auth = null);

/// <summary>How the service signs in to an event handler (upstream <c>UpstreamAuthSettings</c>).</summary>
public sealed class AzureWebPubSubUpstreamAuthSettings
{
    public AzureWebPubSubUpstreamAuthType AuthType { get; set; } = AzureWebPubSubUpstreamAuthType.ManagedIdentity;

    /// <summary>The application ID URI (or client ID) of the event handler's app registration: the audience of the token the service sends.</summary>
    public string? ManagedIdentityResource { get; set; }
}

/// <summary>The kinds of <see cref="AzureWebPubSubUpstreamAuthSettings"/>.</summary>
public enum AzureWebPubSubUpstreamAuthType
{
    None,

    /// <summary>A token of the service's managed identity, which has to be enabled on the service.</summary>
    ManagedIdentity,
}

/// <summary>A hub in an <see cref="AzureWebPubSubResource"/>.</summary>
public sealed class AzureWebPubSubHubResource(string name, string hubName, AzureWebPubSubResource parent) : Resource(name), IResourceWithConnectionString, IResourceWithParent<AzureWebPubSubResource>
{
    public AzureWebPubSubResource Parent { get; } = parent;
    public string HubName { get; set; } = hubName;
    public List<AzureWebPubSubEventHandler> EventHandlers { get; } = [];
    internal string Id => PulumiAzureProgramExtensions.ToPulumiId(Name);

    public ReferenceExpression ConnectionStringExpression =>
        ReferenceExpression.Create($"{Parent.ConnectionStringExpression};Hub={HubName}");
}

/// <summary>Roles the annotated resource's identity should get on a service (replaces the default).</summary>
internal sealed class AzureWebPubSubRoleAnnotation(AzureWebPubSubResource target, AzureWebPubSubRole[] roles) : IPulumiStackDependencyAnnotation
{
    IResource IPulumiStackDependencyAnnotation.Dependency => Target;

    public AzureWebPubSubResource Target { get; } = target;
    public AzureWebPubSubRole[] Roles { get; } = roles;
}
