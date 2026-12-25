using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.Base;
using PulumiExpr = Sheridan.Aspire.Pulumi.Provisioning.PulumiExpr;
using Sheridan.Aspire.Pulumi.Azure.Network;

namespace Sheridan.Aspire.Pulumi.Azure.SignalR;

/// <summary>
/// An Azure SignalR Service provisioned by Pulumi (azure-native), mirroring Aspire.Hosting.Azure.SignalR's Bicep:
/// <c>Microsoft.SignalRService/signalR</c> of kind SignalR, SKU Free_F1 (capacity 1), local auth disabled, CORS allowing
/// any origin and the <c>ServiceMode</c> feature. Compute environments hosting an app that references the service are
/// granted SignalR App Server (and SignalR REST API Owner in Serverless mode) by default (override with WithRoleAssignments).
/// </summary>
public sealed class AzureSignalRResource(string name) : PulumiAzureResource(name), IResourceWithConnectionString, IPulumiPrivateEndpointTarget, IPulumiExistingResource, IPulumiRunAsExistingResource
{
    string IPulumiRunAsExistingResource.RunAsExistingDomain => "service.signalr.net";
    string? IPulumiRunAsExistingResource.RunAsExistingConflict => Emulator is null ? null : "it is configured to run as an emulator.";

    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingServiceName = name;
        ExistingServiceResourceGroup = resourceGroupName;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    string IPulumiAzureResourceWithId.IdExpression => $"${{{Id}.id}}";
    string IPulumiPrivateEndpointTarget.PrivateLinkGroupId => "signalr";
    string IPulumiPrivateEndpointTarget.PrivateDnsZoneName => "privatelink.service.signalr.net";
    /// <summary>Roles granted by default. Serverless apps use the REST API of the service, which SignalR App Server doesn't cover.</summary>
    internal IReadOnlyList<AzureSignalRRole> DefaultRoles => ServiceMode == AzureSignalRServiceMode.Serverless
        ? [AzureSignalRRole.SignalRAppServer, AzureSignalRRole.SignalRRestApiOwner]
        : [AzureSignalRRole.SignalRAppServer];

    public AzureSignalRServiceMode ServiceMode { get; set; } = AzureSignalRServiceMode.Default;
    /// <summary>SKU name (default Free_F1, as in the official integration).</summary>
    /// <remarks>Reads <c>Free_F1</c> until set, although a service with a private endpoint, which the free tier lacks, is then created as <c>Standard_S1</c>.</remarks>
    public string Sku
    {
        get => _sku ?? "Free_F1";
        set => _sku = value;
    }
    private string? _sku;
    public int Capacity { get; set; } = 1;

    /// <summary>Name of an existing service (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, the service itself is not created.</summary>
    public string? ExistingServiceName { get; internal set; }

    /// <summary>Resource group of the existing service (set by <c>AsExisting</c>); null means the resource group configured for this resource.</summary>
    public string? ExistingServiceResourceGroup { get; internal set; }

    internal PulumiOutputReference OutputRef(string suffix) =>
        Output(suffix);

    /// <summary>The service host name, e.g. <c>sig-xyz.service.signalr.net</c>.</summary>
    public PulumiOutputReference HostName => OutputRef("HostName");
    public PulumiOutputReference NameOutput => OutputRef("Name");

    /// <summary>The local emulator that replaces this service in run mode (see <c>RunAsEmulator</c>).</summary>
    public AzureSignalREmulatorResource? Emulator { get; internal set; }

    /// <summary>Whether the service runs as a local emulator instead of in Azure.</summary>
    public bool IsEmulator => Emulator is not null;

    /// <summary>The service URI, <c>https://{HostName}</c>, or the emulator's URL.</summary>
    public ReferenceExpression UriExpression => Emulator is { } emulator
        ? ReferenceExpression.Create($"{emulator.Url}")
        : RunAsExistingHost is { } host
        ? ReferenceExpression.Create($"https://{host}")
        : ReferenceExpression.Create($"https://{HostName}");

    public ReferenceExpression ConnectionStringExpression => Emulator is { } emulator
        ? ReferenceExpression.Create($"Endpoint={emulator.Url};AccessKey={AzureSignalREmulatorResource.AccessKey};Version=1.0;")
        : ReferenceExpression.Create($"Endpoint={UriExpression};AuthType=azure");

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string rg, string location)
    {
        if (ExistingServiceName is { } existing)
        {
            RequireExistingResourceGroup("SignalR service");
            // A group given to AsExisting wins, and the children live in it too.
            rg = ExistingServiceResourceGroup ?? rg;
            // The lookup variable shares the service's id, so ${id}.name / .id resolve as for a created service.
            program.Variables[Id] = PulumiExpr.Invoke("azure-native:signalrservice:getSignalR",
                new Dictionary<string, object?> { ["resourceGroupName"] = rg, ["resourceName"] = existing });
        }
        else
        // Named by the naming layer ({project}-{resource}-{stack}, normalised for SignalRService); override with WithAzureName.
        // An infra target: role assignments are created in the targeted provision pass and depend on the service.
        program.AddInfraResource(Id, "azure-native:signalrservice:SignalR", new Dictionary<string, object?>
        {
            ["type"] = "azure-native:signalrservice:SignalR",
            ["properties"] = new Dictionary<string, object?>
            {
                ["resourceName"] = NameFor(AzureNameKind.SignalRService),
                ["resourceGroupName"] = rg,
                ["location"] = location,
                ["kind"] = "SignalR",
                ["sku"] = new Dictionary<string, object?> { ["name"] = _sku ?? (context.Model.HasPrivateEndpoint(this) ? "Standard_S1" : "Free_F1"), ["capacity"] = Capacity },
                ["cors"] = new Dictionary<string, object?> { ["allowedOrigins"] = new List<object?> { "*" } },
                ["disableLocalAuth"] = true,
                ["features"] = new List<object?>
                {
                    new Dictionary<string, object?> { ["flag"] = "ServiceMode", ["value"] = ServiceMode.ToString() },
                },
                ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = Name },
            },
        });

        program.Outputs[$"{Id}HostName"] = $"${{{Id}.hostName}}";
        if (ExistingServiceName is null && context.Model.HasPrivateEndpoint(this))
            ((IDictionary<string, object?>)((IDictionary<string, object?>)program.Resources[Id]!)["properties"]!)["publicNetworkAccess"] = "Disabled";

        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";

        AddRoleAssignments(program, context);
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        if (ExistingServiceName is null)
            program.RequireSkuForPrivateEndpoint(context.Model, this, Id, sku => !sku.StartsWith("Free", StringComparison.OrdinalIgnoreCase), "a Standard or Premium SignalR service");
        return Task.CompletedTask;
    }

    /// <summary>Grants each compute environment hosting a referencing app its roles on the service.</summary>
    private void AddRoleAssignments(PulumiProgram program, PipelineStepContext ctx)
    {
        var grants = new Dictionary<IPulumiManagedIdentityResource, HashSet<AzureSignalRRole>>();
        foreach (var consumer in ctx.Model.GetComputeResources())
        {
            var custom = consumer.Annotations.OfType<AzureSignalRRoleAnnotation>().Where(a => a.Target == this).ToList();
            // Explicit WithRoleAssignments applies on its own (as upstream); the default roles need a reference.
            if (custom.Count == 0 && !consumer.Annotations.OfType<ResourceRelationshipAnnotation>().Any(a => a.Resource == this)) continue;
            IEnumerable<AzureSignalRRole> roles = custom.Count > 0 ? custom.SelectMany(a => a.Roles) : DefaultRoles;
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
                    AzureSignalRRoles.RoleDefinitionId(role), $"${{{Id}.id}}");
        }
    }
}

/// <summary>Roles the annotated resource's identity should get on a service (replaces the default).</summary>
internal sealed class AzureSignalRRoleAnnotation(AzureSignalRResource target, AzureSignalRRole[] roles) : IPulumiStackDependencyAnnotation
{
    IResource IPulumiStackDependencyAnnotation.Dependency => Target;

    public AzureSignalRResource Target { get; } = target;
    public AzureSignalRRole[] Roles { get; } = roles;
}
