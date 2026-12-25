using System.Text;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Network;

namespace Sheridan.Aspire.Pulumi.Azure.ContainerRegistry;

/// <summary>A scheduled <c>acr purge</c> task (see <c>WithPurgeTask</c>).</summary>
public sealed record AzureContainerRegistryPurgeTask(string Schedule, string Filter, string Ago, int Keep);

/// <summary>Role assignments requested for a principal resource on a registry (see <c>WithRoleAssignments</c>).</summary>
public sealed class AzureContainerRegistryRoleAssignmentAnnotation(AzureContainerRegistryResource registry, AzureContainerRegistryRole[] roles) : IPulumiStackDependencyAnnotation
{
    IResource IPulumiStackDependencyAnnotation.Dependency => Registry;

    public AzureContainerRegistryResource Registry { get; } = registry;
    public AzureContainerRegistryRole[] Roles { get; } = roles;
}

/// <summary>
/// An Azure Container Registry provisioned by Pulumi (azure-native). Pulumi counterpart of the official
/// <c>AzureContainerRegistryResource</c>: Basic-SKU registry, optional purge tasks, and role assignments.
/// </summary>
public sealed class AzureContainerRegistryResource(string name) : PulumiAzureResource(name), IContainerRegistry, IPulumiPrivateEndpointTarget, IPulumiExistingResource
{
    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingRegistryName = name;
        ExistingRegistryResourceGroup = resourceGroupName;
        // Also marks a resource group as configured so none is created just for the lookup.
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    string IPulumiAzureResourceWithId.IdExpression => $"${{{Id}.id}}";
    string IPulumiPrivateEndpointTarget.PrivateLinkGroupId => "registry";
    string IPulumiPrivateEndpointTarget.PrivateDnsZoneName => "privatelink.azurecr.io";
    /// <summary>Name of an existing registry (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, the registry itself is not created.</summary>
    public string? ExistingRegistryName { get; internal set; }

    /// <summary>Resource group of the existing registry (set by <c>AsExisting</c>); null means the resource group configured for this resource.</summary>
    public string? ExistingRegistryResourceGroup { get; internal set; }

    public List<AzureContainerRegistryPurgeTask> PurgeTasks { get; } = [];

    public PulumiOutputReference NameOutputReference => Output("Name");
    public PulumiOutputReference RegistryEndpoint => Output("LoginServer");
    public PulumiOutputReference RegistryId => Output("Id");

    ReferenceExpression IContainerRegistry.Name => ReferenceExpression.Create($"{NameOutputReference}");
    ReferenceExpression IContainerRegistry.Endpoint => ReferenceExpression.Create($"{RegistryEndpoint}");

    /// <summary>Emits the <c>getRegistry</c> lookup under the registry's id, so ${id}.name / .id / .loginServer resolve as for a created registry.</summary>
    internal void AddExistingLookup(PulumiProgram program, string resourceGroup)
    {
        if (ExistingRegistryResourceGroup is null && !HasConfiguredResourceGroup)
            throw new InvalidOperationException(
                $"'{Name}' is an existing container registry but no resource group is known. Pass resourceGroupName to AsExisting/PublishAsExisting, or add it with a resource group that is AsExisting.");
        if (PurgeTasks.Count > 0)
            throw new InvalidOperationException($"'{Name}' is an existing registry; purge tasks are not applied to existing registries. Remove WithPurgeTask.");
        program.Variables[Id] = new Dictionary<string, object?>
        {
            ["fn::invoke"] = new Dictionary<string, object?>
            {
                ["function"] = "azure-native:containerregistry:getRegistry",
                ["arguments"] = new Dictionary<string, object?>
                {
                    ["resourceGroupName"] = ExistingRegistryResourceGroup ?? resourceGroup,
                    ["registryName"] = ExistingRegistryName,
                },
            },
        };
    }

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
        if (ExistingRegistryName is not null)
            AddExistingLookup(program, resourceGroup);
        else
        // Registry names are global and alphanumeric only: {project}{name}{stack}, shortened with a hash when too long.
        program.AddInfraResource(Id, "azure-native:containerregistry:Registry", new()
        {
            ["type"] = "azure-native:containerregistry:Registry",
            ["properties"] = new Dictionary<string, object?>
            {
                ["registryName"] = NameFor(AzureNameKind.ContainerRegistry),
                ["resourceGroupName"] = resourceGroup,
                ["location"] = location,
                ["sku"] = new Dictionary<string, object?> { ["name"] = context.Model.HasPrivateEndpoint(this) ? "Premium" : "Basic" },
                ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = Name },
            },
        });

        if (ExistingRegistryName is null && context.Model.HasPrivateEndpoint(this))
            ((IDictionary<string, object?>)((IDictionary<string, object?>)program.Resources[Id]!)["properties"]!)["publicNetworkAccess"] = "Disabled";

        for (var i = 0; i < PurgeTasks.Count; i++)
        {
            var t = PurgeTasks[i];
            var cmd = BuildPurgeTaskContent(t);
            program.AddInfraResource($"{Id}PurgeOldImages{i}", "azure-native:containerregistry:Task", new()
            {
                ["type"] = "azure-native:containerregistry:Task",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["taskName"] = PurgeTasks.Count == 1 ? "purgeOldImages" : $"purgeOldImages{i}",
                    ["registryName"] = $"${{{Id}.name}}",
                    ["resourceGroupName"] = resourceGroup,
                    ["location"] = location,
                    ["platform"] = new Dictionary<string, object?> { ["os"] = "Linux" },
                    ["step"] = new Dictionary<string, object?>
                    {
                        ["type"] = "EncodedTask",
                        ["encodedTaskContent"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(cmd)),
                    },
                    ["trigger"] = new Dictionary<string, object?>
                    {
                        ["timerTriggers"] = new List<object?>
                        {
                            new Dictionary<string, object?> { ["name"] = "purgeOldImages_trigger", ["schedule"] = t.Schedule },
                        },
                    },
                },
            });
        }

        AddRoleAssignments(program, context);

        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        program.Outputs[$"{Id}LoginServer"] = $"${{{Id}.loginServer}}";
        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        if (ExistingRegistryName is null)
            program.RequireSkuForPrivateEndpoint(context.Model, this, Id, sku => sku.Equals("Premium", StringComparison.OrdinalIgnoreCase), "a Premium container registry");
        return Task.CompletedTask;
    }

    /// <summary>
    /// The ACR task YAML for a purge task. Matching tags older than <c>Ago</c> are deleted while the newest <c>Keep</c> per
    /// repository are kept; eligible untagged manifests in matching repositories are always removed too (irreversible, and
    /// can break digest-based pulls), mirroring upstream Aspire. The acr-cli image is pinned because the built-in <c>acr</c>
    /// alias may predate <c>--max-untagged-manifests</c>, and <c>--min-tags</c> replaces <c>--keep</c>, which acr-cli rejects
    /// together with the manifest-count flags.
    /// </summary>
    internal static string BuildPurgeTaskContent(AzureContainerRegistryPurgeTask t) =>
        $"version: v1.1.0\nsteps:\n- cmd: mcr.microsoft.com/acr/acr-cli:0.21 purge --filter '{t.Filter}' --ago {t.Ago} --min-tags {t.Keep} --untagged --max-untagged-manifests 0";

    private void AddRoleAssignments(PulumiProgram program, PipelineStepContext context)
    {
        var assigned = new HashSet<(string, AzureContainerRegistryRole)>();
        foreach (var resource in context.Model.Resources)
        {
            foreach (var a in resource.Annotations.OfType<AzureContainerRegistryRoleAssignmentAnnotation>().Where(a => a.Registry == this))
            {
                foreach (var principal in Principals(resource))
                {
                    // By identity, not resource: an environment and its pull identity are one to Azure.
                    var principalId = PrincipalIdExpression(principal);
                    foreach (var role in a.Roles.Distinct())
                    {
                        // Azure refuses a second assignment of a role to one identity: two apps of an environment share
                        // theirs, and an environment already grants its pull identity AcrPull.
                        if (!assigned.Add((principalId, role)) || role == AzureContainerRegistryRole.AcrPull
                            && context.Model.Resources.OfType<IPulumiAcrPullGrant>().Any(g => g.GrantsAcrPull(principalId, this)))
                            continue;
                        program.AddRoleAssignment($"{Id}{PulumiAzureProgramExtensions.ToPulumiId(principal.Name)}{role}",
                            principalId, role.RoleDefinitionId(), $"${{{Id}.id}}");
                    }
                }
            }
        }
    }

    // A compute resource stands for the identities it runs as, as in the other packages' WithRoleAssignments.
    private IEnumerable<IResource> Principals(IResource resource)
    {
        if (resource is PulumiAzureUserAssignedIdentityResource or IPulumiManagedIdentityResource)
            return [resource];
        var identities = resource.GetManagedIdentities(this).Cast<IResource>().ToList();
        return identities.Count > 0 ? identities : [resource];
    }

    private static string PrincipalIdExpression(IResource resource) => resource switch
    {
        PulumiAzureUserAssignedIdentityResource id => $"${{{id.Id}.principalId}}",
        IPulumiManagedIdentityResource managed => managed.PrincipalIdExpression,
        _ => throw new InvalidOperationException(
            $"Cannot assign registry roles to '{resource.Name}': it does not run as a Pulumi-managed identity " +
            "(use a compute resource, a Pulumi user-assigned identity or a Pulumi compute environment)."),
    };
}

/// <summary>A resource whose program grants an identity <c>AcrPull</c> on a registry by itself, such as a Container Apps environment.</summary>
public interface IPulumiAcrPullGrant : IResource
{
    bool GrantsAcrPull(string principalIdExpression, AzureContainerRegistryResource registry);
}
