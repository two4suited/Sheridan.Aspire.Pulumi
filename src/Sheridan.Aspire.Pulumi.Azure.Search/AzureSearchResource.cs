using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.Base;
using PulumiExpr = Sheridan.Aspire.Pulumi.Provisioning.PulumiExpr;
using Sheridan.Aspire.Pulumi.Azure.Network;

namespace Sheridan.Aspire.Pulumi.Azure.Search;

/// <summary>
/// An Azure AI Search service provisioned by Pulumi (azure-native), mirroring Aspire.Hosting.Azure.Search's Bicep:
/// a basic-SKU service (1 partition, 1 replica) with local (key) auth disabled. Compute environments hosting an app that
/// references the service are granted Search Index Data Contributor and Search Service Contributor by default
/// (override with WithRoleAssignments).
/// </summary>
public sealed class AzureSearchResource(string name) : PulumiAzureResource(name), IResourceWithConnectionString, IPulumiPrivateEndpointTarget, IPulumiExistingResource, IPulumiRunAsExistingResource
{
    string IPulumiRunAsExistingResource.RunAsExistingDomain => "search.windows.net";

    /// <summary>Name of an existing search service (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, it is looked up instead of created.</summary>
    public string? ExistingServiceName { get; internal set; }

    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingServiceName = name;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    string IPulumiAzureResourceWithId.IdExpression => $"${{{Id}.id}}";
    string IPulumiPrivateEndpointTarget.PrivateLinkGroupId => "searchService";
    string IPulumiPrivateEndpointTarget.PrivateDnsZoneName => "privatelink.search.windows.net";
    internal static readonly AzureSearchRole[] DefaultRoles = [AzureSearchRole.SearchIndexDataContributor, AzureSearchRole.SearchServiceContributor];

    /// <summary>Service SKU (default basic, as in the official integration).</summary>
    public string Sku { get; set; } = "basic";

    internal PulumiOutputReference OutputRef(string suffix) =>
        Output(suffix);

    /// <summary>The service endpoint, e.g. <c>https://svc.search.windows.net</c>.</summary>
    public PulumiOutputReference Endpoint => OutputRef("Endpoint");
    public PulumiOutputReference NameOutput => OutputRef("Name");

    public ReferenceExpression ConnectionStringExpression => ReferenceExpression.Create($"Endpoint={UriExpression}");

    private ReferenceExpression UriExpression => RunAsExistingHost is { } host
        ? ReferenceExpression.Create($"https://{host}")
        : ReferenceExpression.Create($"{Endpoint}");

    IEnumerable<KeyValuePair<string, ReferenceExpression>> IResourceWithConnectionString.GetConnectionProperties()
    {
        yield return new("Uri", UriExpression);
    }

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string rg, string location)
    {
        // Named by the naming layer ({project}-{resource}-{stack}, normalised for SearchService); override with WithAzureName.
        if (ExistingServiceName is { } existing)
            AddExistingLookup(program, Id, "azure-native:search:getService", "search service",
                new() { ["resourceGroupName"] = rg, ["searchServiceName"] = existing });
        else
            program.Resources[Id] = new Dictionary<string, object?>
        {
            ["type"] = "azure-native:search:Service",
            ["properties"] = new Dictionary<string, object?>
            {
                ["searchServiceName"] = NameFor(AzureNameKind.SearchService),
                ["resourceGroupName"] = rg,
                ["location"] = location,
                ["hostingMode"] = "Default",
                ["disableLocalAuth"] = true,
                ["partitionCount"] = 1,
                ["replicaCount"] = 1,
                ["sku"] = new Dictionary<string, object?> { ["name"] = Sku },
                ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = Name },
            },
        };

        if (ExistingServiceName is null && context.Model.HasPrivateEndpoint(this))
            ((IDictionary<string, object?>)((IDictionary<string, object?>)program.Resources[Id]!)["properties"]!)["publicNetworkAccess"] = "Disabled";

        // 'https://${search.name}.search.windows.net'
        program.Outputs[$"{Id}Endpoint"] = PulumiExpr.Join("", "https://", $"${{{Id}.name}}", ".search.windows.net");
        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";

        AddRoleAssignments(program, context);
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        if (ExistingServiceName is null)
            program.RequireSkuForPrivateEndpoint(context.Model, this, Id, sku => !sku.Equals("free", StringComparison.OrdinalIgnoreCase), "a basic or standard search service");
        return Task.CompletedTask;
    }

    /// <summary>Grants each compute environment hosting a referencing app its roles on the service.</summary>
    private void AddRoleAssignments(PulumiProgram program, PipelineStepContext ctx)
    {
        var grants = new Dictionary<IPulumiManagedIdentityResource, HashSet<AzureSearchRole>>();
        foreach (var consumer in ctx.Model.GetComputeResources())
        {
            var custom = consumer.Annotations.OfType<AzureSearchRoleAnnotation>().Where(a => a.Target == this).ToList();
            // Explicit WithRoleAssignments applies on its own (as upstream); the default roles need a reference.
            if (custom.Count == 0 && !consumer.Annotations.OfType<ResourceRelationshipAnnotation>().Any(a => a.Resource == this)) continue;
            IEnumerable<AzureSearchRole> roles = custom.Count > 0 ? custom.SelectMany(a => a.Roles) : DefaultRoles;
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
                    AzureSearchRoles.RoleDefinitionId(role), $"${{{Id}.id}}");
        }
    }
}

/// <summary>Roles the annotated resource's identity should get on a service (replaces the default).</summary>
internal sealed class AzureSearchRoleAnnotation(AzureSearchResource target, AzureSearchRole[] roles) : IPulumiStackDependencyAnnotation
{
    IResource IPulumiStackDependencyAnnotation.Dependency => Target;

    public AzureSearchResource Target { get; } = target;
    public AzureSearchRole[] Roles { get; } = roles;
}
