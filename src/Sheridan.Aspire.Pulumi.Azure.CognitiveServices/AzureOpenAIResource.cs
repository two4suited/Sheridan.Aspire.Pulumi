using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Network;

namespace Sheridan.Aspire.Pulumi.Azure.CognitiveServices;

/// <summary>
/// An Azure OpenAI (Cognitive Services, kind OpenAI) account provisioned by Pulumi (azure-native), mirroring
/// Aspire.Hosting.Azure.CognitiveServices's Bicep: an S0 account with local (key) auth disabled and public network access
/// enabled, plus the model deployments added to the builder (created one after another, as in the official Bicep).
/// Compute environments hosting an app that references the account (or one of its deployments) are granted
/// Cognitive Services OpenAI User by default (override with WithRoleAssignments).
/// </summary>
public sealed class AzureOpenAIResource(string name) : PulumiAzureResource(name), IResourceWithConnectionString, IPulumiPrivateEndpointTarget, IPulumiExistingResource
{
    /// <summary>Name of an existing Azure OpenAI account (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, it is looked up instead of created.</summary>
    public string? ExistingAccountName { get; internal set; }

    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingAccountName = name;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    string IPulumiAzureResourceWithId.IdExpression => $"${{{Id}.id}}";
    string IPulumiPrivateEndpointTarget.PrivateLinkGroupId => "account";
    string IPulumiPrivateEndpointTarget.PrivateDnsZoneName => "privatelink.openai.azure.com";
    internal static readonly AzureOpenAIRole[] DefaultRoles = [AzureOpenAIRole.CognitiveServicesOpenAIUser];

    /// <summary>Account SKU (default S0, as in the official integration).</summary>
    public string Sku { get; set; } = "S0";

    /// <summary>
    /// Custom sub-domain of the account endpoint (required for Entra ID auth; globally unique, 2-64 letters/digits/hyphens). When null it is composed
    /// as <c>{app}-{resource}-{stack}</c> (shortened with a stable hash when too long; see docs/naming.md). Can also be pinned with WithAzureName.
    /// </summary>
    public string? CustomSubDomainName { get; set; }

    public List<AzureOpenAIDeploymentResource> Deployments { get; } = [];

    internal PulumiOutputReference OutputRef(string suffix) =>
        Output(suffix);

    /// <summary>The account endpoint, e.g. <c>https://myaccount.openai.azure.com/</c>.</summary>
    public PulumiOutputReference Endpoint => OutputRef("Endpoint");
    public PulumiOutputReference NameOutput => OutputRef("Name");

    /// <summary>The connection string, <c>Endpoint=&lt;endpoint&gt;</c>.</summary>
    public ReferenceExpression ConnectionStringExpression => ReferenceExpression.Create($"Endpoint={Endpoint}");

    /// <summary>The service endpoint URI expression.</summary>
    public ReferenceExpression UriExpression => ReferenceExpression.Create($"{Endpoint}");

    IEnumerable<KeyValuePair<string, ReferenceExpression>> IResourceWithConnectionString.GetConnectionProperties()
    {
        yield return new("Uri", UriExpression);
    }

    internal ReferenceExpression GetConnectionString(string deploymentName) =>
        ReferenceExpression.Create($"{ConnectionStringExpression};Deployment={deploymentName}");

    /// <summary>The custom sub-domain: the explicit <see cref="CustomSubDomainName"/> (validated) or one composed from the app, resource and stack names.</summary>
    private string SubDomain() => CustomSubDomainName is { } custom
        ? AzureNaming.ValidateOverride(AzureNameKind.CognitiveServicesSubdomain, custom, nameof(CustomSubDomainName))
        : NameFor(AzureNameKind.CognitiveServicesSubdomain);

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string rg, string location)
    {
        program.AddClientConfig();

        // accountName and the custom sub-domain are composed from the app, resource and stack names (see docs/naming.md),
        // replacing the provider's random suffix / Bicep's uniqueString.
        // An infra target: role assignments are created in the targeted provision pass and depend on the account.
        if (ExistingAccountName is { } existing)
            AddExistingLookup(program, Id, "azure-native:cognitiveservices:getAccount", "Azure OpenAI account",
                new() { ["resourceGroupName"] = rg, ["accountName"] = existing });
        else
            program.AddInfraResource(Id, "azure-native:cognitiveservices:Account", new Dictionary<string, object?>
        {
            ["type"] = "azure-native:cognitiveservices:Account",
            ["properties"] = new Dictionary<string, object?>
            {
                ["resourceGroupName"] = rg,
                ["accountName"] = NameFor(AzureNameKind.CognitiveServicesAccount),
                ["location"] = location,
                ["kind"] = "OpenAI",
                ["sku"] = new Dictionary<string, object?> { ["name"] = Sku },
                ["properties"] = new Dictionary<string, object?>
                {
                    ["customSubDomainName"] = SubDomain(),
                    ["publicNetworkAccess"] = context.Model.HasPrivateEndpoint(this) ? "Disabled" : "Enabled",
                    ["disableLocalAuth"] = true,
                },
                ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = Name },
            },
        });

        string? previous = null;
        foreach (var d in Deployments)
        {
            using var dScope = program.BeginResource(d);
            var id = $"{Id}{d.Id}";
            var def = new Dictionary<string, object?>
            {
                ["type"] = "azure-native:cognitiveservices:Deployment",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["resourceGroupName"] = rg,
                    ["accountName"] = $"${{{Id}.name}}",
                    ["deploymentName"] = d.DeploymentName,
                    ["properties"] = new Dictionary<string, object?>
                    {
                        ["model"] = new Dictionary<string, object?>
                        {
                            ["format"] = "OpenAI",
                            ["name"] = d.ModelName,
                            ["version"] = d.ModelVersion,
                        },
                    },
                    ["sku"] = new Dictionary<string, object?> { ["name"] = d.SkuName, ["capacity"] = d.SkuCapacity },
                },
            };
            // Azure rejects concurrent deployment writes on one account, so chain them (the official Bicep does the same).
            if (previous is not null)
                def["options"] = new Dictionary<string, object?> { ["dependsOn"] = new List<object?> { $"${{{previous}}}" } };
            program.Resources[id] = def;
            previous = id;
        }

        program.Outputs[$"{Id}Endpoint"] = $"${{{Id}.properties.endpoint}}";
        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";

        AddRoleAssignments(program, context);
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        return Task.CompletedTask;
    }

    private bool IsReferencedBy(IResource consumer)
    {
        var referenced = consumer.Annotations.OfType<ResourceRelationshipAnnotation>().Select(a => a.Resource).ToList();
        return referenced.Contains(this) || Deployments.Any(referenced.Contains);
    }

    /// <summary>Grants each compute environment hosting a referencing app its roles on the account.</summary>
    private void AddRoleAssignments(PulumiProgram program, PipelineStepContext ctx)
    {
        var grants = new Dictionary<IPulumiManagedIdentityResource, HashSet<AzureOpenAIRole>>();
        foreach (var consumer in ctx.Model.GetComputeResources())
        {
            var custom = consumer.Annotations.OfType<AzureOpenAIRoleAnnotation>().Where(a => a.Target == this).ToList();
            // Explicit WithRoleAssignments applies on its own (as upstream); the default roles need a reference.
            if (custom.Count == 0 && !IsReferencedBy(consumer)) continue;
            IEnumerable<AzureOpenAIRole> roles = custom.Count > 0 ? custom.SelectMany(a => a.Roles) : DefaultRoles;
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
                    AzureOpenAIRoles.RoleDefinitionId(role), $"${{{Id}.id}}");
        }
    }
}

/// <summary>A model deployment of an <see cref="AzureOpenAIResource"/> (connection string = account connection string + <c>;Deployment=</c>).</summary>
public sealed class AzureOpenAIDeploymentResource : Resource, IResourceWithConnectionString, IResourceWithParent<AzureOpenAIResource>
{
    private string _deploymentName;
    private string _modelName;
    private string _modelVersion;
    private string _skuName = "Standard";

    public AzureOpenAIDeploymentResource(string name, string modelName, string modelVersion, AzureOpenAIResource parent) : base(name)
    {
        ArgumentException.ThrowIfNullOrEmpty(modelName);
        ArgumentException.ThrowIfNullOrEmpty(modelVersion);
        ArgumentNullException.ThrowIfNull(parent);
        _deploymentName = name;
        _modelName = modelName;
        _modelVersion = modelVersion;
        Parent = parent;
    }

    public AzureOpenAIResource Parent { get; }

    /// <summary>The deployment name in Azure (defaults to the resource name).</summary>
    public string DeploymentName { get => _deploymentName; set { ArgumentException.ThrowIfNullOrEmpty(value); _deploymentName = value; } }
    public string ModelName { get => _modelName; set { ArgumentException.ThrowIfNullOrEmpty(value); _modelName = value; } }
    public string ModelVersion { get => _modelVersion; set { ArgumentException.ThrowIfNullOrEmpty(value); _modelVersion = value; } }
    /// <summary>Deployment SKU (default Standard).</summary>
    public string SkuName { get => _skuName; set { ArgumentException.ThrowIfNullOrEmpty(value); _skuName = value; } }
    /// <summary>Deployment SKU capacity (default 8).</summary>
    public int SkuCapacity { get; set; } = 8;

    internal string Id => PulumiAzureProgramExtensions.ToPulumiId(Name);

    public ReferenceExpression ConnectionStringExpression => Parent.GetConnectionString(DeploymentName);

    IEnumerable<KeyValuePair<string, ReferenceExpression>> IResourceWithConnectionString.GetConnectionProperties()
    {
        foreach (var property in ((IResourceWithConnectionString)Parent).GetConnectionProperties())
            yield return property;
        yield return new("ModelName", ReferenceExpression.Create($"{DeploymentName}"));
    }
}

/// <summary>Roles the annotated resource's identity should get on an account (replaces the default).</summary>
internal sealed class AzureOpenAIRoleAnnotation(AzureOpenAIResource target, AzureOpenAIRole[] roles) : IPulumiStackDependencyAnnotation
{
    IResource IPulumiStackDependencyAnnotation.Dependency => Target;

    public AzureOpenAIResource Target { get; } = target;
    public AzureOpenAIRole[] Roles { get; } = roles;
}
