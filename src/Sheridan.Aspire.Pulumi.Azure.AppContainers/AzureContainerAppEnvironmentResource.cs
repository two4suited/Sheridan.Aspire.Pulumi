using System.Globalization;
using System.Text.RegularExpressions;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.ContainerRegistry;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.OperationalInsights;
using Microsoft.Extensions.Logging;

namespace Sheridan.Aspire.Pulumi.Azure.AppContainers;

/// <summary>
/// An Azure Container Apps environment provisioned by Pulumi (azure-native). Pulumi counterpart of the official
/// <c>AzureContainerAppEnvironmentResource</c>: resource group, Log Analytics workspace, container registry, ACR pull
/// identity (with AcrPull), consumption workload profile, Aspire dashboard and managed environment. Compute resources
/// that target it are built, pushed to the registry and deployed as container apps (or container jobs).
/// </summary>
public sealed class AzureContainerAppEnvironmentResource : PulumiAzureResource, IComputeEnvironmentResource, IContainerRegistry, IPulumiManagedIdentityResource, IRegionalPrivateEndpointTarget, IPulumiPublicEndpointEnvironment, IPulumiDelegatedSubnetResource, IPulumiAcrPullGrant, IPulumiExistingResource
{
    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingEnvironmentName = name;
        ExistingEnvironmentResourceGroup = resourceGroupName;
    }

    // Required for the workload profiles environment created here.
    string IPulumiDelegatedSubnetResource.DelegatedSubnetServiceName => "Microsoft.App/environments";

    private const string AcrLoginTag = "acr-login";
    private const string AcrPullRoleId = "7f951dda-4ed3-4680-a7ca-43fe172d538d";

    // IPulumiPrivateEndpointTarget: group 'managedEnvironments'. The zone name embeds the region. This one, from WithLocation
    // (default 'eastus', the generated stack's default 'location'), names the Aspire and Pulumi resources of the zone.
    string IPulumiAzureResourceWithId.IdExpression => $"${{{Id}.id}}";
    string IPulumiPrivateEndpointTarget.PrivateLinkGroupId => "managedEnvironments";
    string IPulumiPrivateEndpointTarget.PrivateDnsZoneName => ZoneNameFor(Location ?? "eastus");
    string IRegionalPrivateEndpointTarget.PrivateDnsZoneSuffix => ".azurecontainerapps.io";

    private static string ZoneNameFor(string region) => $"privatelink.{region.Replace(" ", "").ToLowerInvariant()}.azurecontainerapps.io";

    string? IRegionalPrivateEndpointTarget.FindPrivateDnsZoneName(PulumiProgram program, PulumiStackResource stack)
    {
        // Only Azure knows where an existing environment is, unless WithLocation says so.
        if (ExistingEnvironmentName is not null) return Location is null ? null : ZoneNameFor(Location);
        // From the program, as ConfigureInfrastructure can set it too.
        if (!program.Resources.TryGetValue(Id, out var value) || value is not IDictionary<string, object?> environment
            || !environment.TryGetValue("properties", out var p) || p is not IDictionary<string, object?> properties
            || !properties.TryGetValue("location", out var l) || l is not string location) return null;
        if (location == "${location}")
            location = stack.StackConfig.GetValueOrDefault("location") ?? stack.StackConfig.GetValueOrDefault($"{stack.ProjectName}:location") ?? "eastus";
        return location.Contains("${", StringComparison.Ordinal) ? null : ZoneNameFor(location);
    }

    /// <summary>True when a private endpoint (<c>AddPrivateEndpoint</c>) targets this environment.</summary>
    internal bool HasPrivateEndpoint(DistributedApplicationModel model) =>
        model.Resources.OfType<PulumiPrivateEndpointResource>().Any(e => ReferenceEquals(e.Target, this));

    public AzureContainerAppEnvironmentResource(string name) : base(name)
    {
        Annotations.Add(new PipelineStepAnnotation(_ => (IEnumerable<PipelineStep>)
        [
            new PipelineStep
            {
                Name = $"pulumi-prepare-{name}",
                Description = $"Targets compute resources at the Container Apps environment '{name}'",
                Action = PrepareDeploymentTargetsAsync,
                DependsOnSteps = [WellKnownPipelineSteps.ValidateComputeEnvironments],
                RequiredBySteps = [WellKnownPipelineSteps.BeforeStart],
            },
            new PipelineStep
            {
                Name = $"acr-login-{name}",
                Description = $"Log the container runtime in to the registry of '{name}'",
                Tags = [AcrLoginTag],
                Action = LoginToRegistryAsync,
            },
        ]));

        Annotations.Add(new PipelineConfigurationAnnotation(context =>
        {
            var stack = context.Model.FindPulumiStack(this);
            if (stack is null) return;

            var provision = context.GetSteps(stack, WellKnownPipelineTags.ProvisionInfrastructure);
            var deploy = context.GetSteps(stack, WellKnownPipelineTags.DeployCompute);
            var login = context.GetSteps(this, AcrLoginTag);
            login.DependsOn(provision);

            foreach (var r in context.Model.GetComputeResources().Where(IsTargeted))
            {
                var push = context.GetSteps(r, WellKnownPipelineTags.PushContainerImage);
                push.DependsOn(login);
                deploy.DependsOn(push);
            }

            foreach (var r in context.Model.GetBuildResources())
            {
                context.GetSteps(r, WellKnownPipelineTags.BuildCompute)
                    .RequiredBy(WellKnownPipelineSteps.Deploy)
                    .DependsOn(WellKnownPipelineSteps.DeployPrereq);
            }
        }));
    }

    /// <summary>Name of an existing managed environment (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, the environment itself is not created.</summary>
    public string? ExistingEnvironmentName { get; internal set; }

    /// <summary>Resource group of the existing managed environment; null means the resource group this resource is configured with.</summary>
    public string? ExistingEnvironmentResourceGroup { get; internal set; }

    /// <summary>A registry to use instead of the environment's own (see <c>WithAzureContainerRegistry</c>).</summary>
    public AzureContainerRegistryResource? Registry { get; set; }

    /// <summary>A Log Analytics workspace to use instead of the environment's own (see <c>WithAzureLogAnalyticsWorkspace</c>).</summary>
    public LogAnalyticsWorkspaceResource? LogAnalyticsWorkspace { get; set; }

    /// <summary>A user-assigned identity to use for ACR pulls instead of the environment's own (see <c>WithAcrPullIdentity</c>).</summary>
    public PulumiAzureUserAssignedIdentityResource? PullIdentity { get; set; }

    /// <summary>Whether the Aspire dashboard component is added to the environment (see <c>WithDashboard</c>); default true as upstream.</summary>
    public bool DashboardEnabled { get; set; } = true;

    /// <summary>Whether the AcrPull role assignment and identity-based registry auth are emitted (see <c>WithoutAcrPullRoleAssignment</c>); default true as upstream.</summary>
    public bool AcrPullRoleAssignmentEnabled { get; set; } = true;

    /// <summary>True once <c>WithDashboard</c> was called explicitly.</summary>
    internal bool DashboardConfigured { get; set; }

    /// <summary>
    /// True when images are built into the local container runtime and tagged <c>&lt;loginServer&gt;/&lt;app&gt;:&lt;tag&gt;</c> but not pushed
    /// (see <c>WithLocalImages</c>). Aspire's push step only tags when the registry endpoint is empty, which is how this is done.
    /// </summary>
    public bool LocalImages { get; set; }

    /// <summary>A caller-supplied image tag used instead of the per-deploy timestamp (see <c>WithImageTag</c>).</summary>
    public string? ImageTag { get; set; }

    private PulumiStackResource? _resolvedStack;

    private string TagFor(PulumiStackResource stack) => ImageTag ?? stack.DeployTag;

    private string IdentityRef => PullIdentity?.Id ?? $"{Id}Identity";

    private string RegistryRef => Registry?.Id ?? $"{Id}Registry";

    private bool IsTargeted(IResource r) =>
        r.Annotations.OfType<DeploymentTargetAnnotation>().Any(a => a.ComputeEnvironment == this);

    private PulumiOutputReference EnvOutput(string suffix) =>
        _resolvedStack is { } stack ? Output(stack, suffix) : Output(suffix);

    /// <summary>Pulumi expression for this environment's shared managed identity's principal id; every app targeting it uses this one identity.</summary>
    public string PrincipalIdExpression => $"${{{IdentityRef}.principalId}}";

    public string? PrincipalNameExpression => $"${{{IdentityRef}.name}}";

    public string? ClientIdExpression => $"${{{IdentityRef}.clientId}}";

    bool IPulumiAcrPullGrant.GrantsAcrPull(string principalIdExpression, AzureContainerRegistryResource registry) =>
        AcrPullRoleAssignmentEnabled && Registry == registry && principalIdExpression == PrincipalIdExpression;

    ReferenceExpression IContainerRegistry.Name => ReferenceExpression.Create($"{EnvOutput("RegistryName")}");

    // Empty in local-image mode so Aspire tags the image instead of pushing it (the login server goes into the image name instead).
    ReferenceExpression IContainerRegistry.Endpoint => LocalImages
        ? ReferenceExpression.Create($"")
        : ReferenceExpression.Create($"{EnvOutput("RegistryLoginServer")}");

    ReferenceExpression? IContainerRegistry.Repository => null;

    /// <summary>
    /// The container app (or job) name for a compute resource: its Aspire resource name, lower-cased, when that conforms to the
    /// Microsoft.App rules (2-32 lowercase letters, digits and hyphens, starting with a letter), otherwise a deterministic
    /// shortened name. Unique within the environment's resource group, so no project or stack segments are added.
    /// </summary>
    internal static string ContainerAppName(string computeResourceName, bool job = false) =>
        AzureNaming.ComposeScoped(job ? AzureNameKind.ContainerAppJob : AzureNameKind.ContainerApp, computeResourceName);

    public ReferenceExpression GetHostAddressExpression(EndpointReference endpointReference) =>
        GetEndpointPropertyExpression(endpointReference.Property(EndpointProperty.Host));

    /// <summary>The deployed value of an endpoint property, for readers outside the Pulumi program (the environment's domain is read from the stack's outputs).</summary>
    public ReferenceExpression GetEndpointPropertyExpression(EndpointReferenceExpression endpointReferenceExpression)
    {
        if (!TryGetEndpointValue(endpointReferenceExpression, out var value))
            throw new InvalidOperationException(
                $"'{endpointReferenceExpression.Property}' of endpoint '{endpointReferenceExpression.Endpoint.EndpointName}' of '{endpointReferenceExpression.Endpoint.Resource.Name}' is not available: only endpoints of container apps (not jobs) in Container Apps environment '{Name}' are.");
        var parts = value!.Split(DefaultDomainExpression);
        return parts.Length == 1
            ? ReferenceExpression.Create($"{value}")
            : ReferenceExpression.Create($"{parts[0]}{EnvOutput("DefaultDomain")}{parts[1]}");
    }

    string IPulumiPublicEndpointEnvironment.GetPublicHostExpression(EndpointReference endpoint, DistributedApplicationModel model)
    {
        var app = endpoint.Resource;
        if (app.Annotations.OfType<PulumiContainerAppJobAnnotation>().Any())
            throw new InvalidOperationException($"'{app.Name}' is deployed as a Container Apps job, which has no ingress.");
        if (!endpoint.Exists || endpoint.EndpointAnnotation.UriScheme is not ("http" or "https"))
            throw new InvalidOperationException($"'{endpoint.EndpointName}' is not an http or https endpoint of '{app.Name}'.");
        if (!HttpEndpoints(app).Any(e => e.IsExternal))
            throw new InvalidOperationException(
                $"'{app.Name}' has only internal ingress, which is not publicly reachable. Call WithExternalHttpEndpoints() on it.");
        // Same condition as the publicNetworkAccess: Disabled set on the environment.
        if (Annotations.OfType<PulumiPrivateLinkTargetAnnotation>().Any() || HasPrivateEndpoint(model))
            throw new InvalidOperationException(
                $"Environment '{Name}' of '{app.Name}' has public network access disabled (private link or private endpoint). Use a URL that reaches it, such as Front Door's GetEndpointUrl.");
        return $"${{{AppId(app)}.configuration.ingress.fqdn}}";
    }

    private async Task LoginToRegistryAsync(PipelineStepContext ctx)
    {
        if (LocalImages)
        {
            ctx.Logger.LogInformation("Local images: skipping registry login for '{Environment}'", Name);
            return;
        }

        await CommandLineTool.LoginToRegistryAsync(ctx, EnvOutput("RegistryName"), EnvOutput("SubscriptionId"));
    }

    private Task PrepareDeploymentTargetsAsync(PipelineStepContext ctx)
    {
        if (!ctx.ExecutionContext.IsPublishMode) return Task.CompletedTask;

        _resolvedStack = ResolveStack(ctx);

        foreach (var r in ctx.Model.GetComputeResources())
        {
            var explicitEnv = r.GetComputeEnvironment();
            if (explicitEnv is not null && explicitEnv != this) continue;
            if (IsTargeted(r)) continue;

            r.Annotations.Add(new DeploymentTargetAnnotation(new PulumiContainerAppResource(r.Name, r))
            {
                ContainerRegistry = this,
                ComputeEnvironment = this,
            });

#pragma warning disable ASPIREPIPELINES003
            r.Annotations.Add(new ContainerImagePushOptionsCallbackAnnotation(async c =>
            {
                var imageName = r.Name.ToLowerInvariant();
                c.Options.RemoteImageName = LocalImages
                    ? $"{await EnvOutput("RegistryLoginServer").GetValueAsync(c.CancellationToken)}/{imageName}"
                    : imageName;
                c.Options.RemoteImageTag = TagFor(_resolvedStack);
            }));
#pragma warning restore ASPIREPIPELINES003
        }

        return Task.CompletedTask;
    }

    /// <summary>Rejects settings that can't apply to an existing environment.</summary>
    internal void ValidateExisting(string rg)
    {
        if (ExistingEnvironmentResourceGroup is null && !HasConfiguredResourceGroup)
            throw new InvalidOperationException(
                $"'{Name}' is an existing Container Apps environment but no resource group is known. Pass resourceGroupName to AsExisting/PublishAsExisting, or add it with a resource group that is AsExisting.");
        if (DashboardConfigured && DashboardEnabled)
            throw new InvalidOperationException(
                $"'{Name}' is an existing Container Apps environment; the Aspire dashboard component can't be added to it. Remove WithDashboard.");
        if (Registry is null)
            throw new InvalidOperationException(
                $"'{Name}' is an existing Container Apps environment, so it has no registry of its own to push images to. " +
                "Call WithAzureContainerRegistry with a registry (use AsExisting on AddPulumiAzureContainerRegistry to reuse an existing one).");
        if (LogAnalyticsWorkspace is not null || Annotations.OfType<PulumiDelegatedSubnetAnnotation>().Any() || Annotations.OfType<PulumiPrivateLinkTargetAnnotation>().Any())
            throw new InvalidOperationException(
                $"'{Name}' is an existing Container Apps environment; its Log Analytics workspace, subnet and private link settings can't be changed from here.");
    }

    /// <summary>Emits the <c>getManagedEnvironment</c> lookup under the environment's id, so ${id}.id / .name / .defaultDomain / .location resolve as for a created environment.</summary>
    internal void AddExistingLookup(PulumiProgram program, string rg) =>
        program.Variables[Id] = new Dictionary<string, object?>
        {
            ["fn::invoke"] = new Dictionary<string, object?>
            {
                ["function"] = "azure-native:app:getManagedEnvironment",
                ["arguments"] = new Dictionary<string, object?>
                {
                    ["resourceGroupName"] = ExistingEnvironmentResourceGroup ?? rg,
                    ["environmentName"] = ExistingEnvironmentName,
                },
            },
        };

    protected override async Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext ctx, string rg, string location)
    {
        var stack = _resolvedStack ?? ResolveStack(ctx);
        RequireSameStack(Registry, stack, "container registry");
        RequireSameStack(LogAnalyticsWorkspace, stack, "Log Analytics workspace");
        RequireSameStack(PullIdentity, stack, "ACR pull identity");

        program.AddClientConfig();

        var existing = ExistingEnvironmentName is not null;
        if (existing) ValidateExisting(rg);

        // Log Analytics: the environment's own workspace (upstream '{name}-law') unless one was supplied.
        string lawName = "", lawId = "", lawCustomerId = "", lawResourceGroup = "";
        if (existing)
        {
            // The existing environment already has its logging configured.
        }
        else if (LogAnalyticsWorkspace is { } law)
        {
            lawName = $"${{{law.Id}.name}}";
            lawId = $"${{{law.Id}.id}}";
            lawCustomerId = $"${{{law.Id}.customerId}}";
            lawResourceGroup = law.ResourceGroupNameExpression;
        }
        else
        {
            program.AddInfraResource($"{Id}Logs", "azure-native:operationalinsights:Workspace", new()
            {
                ["type"] = "azure-native:operationalinsights:Workspace",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["workspaceName"] = NameFor(AzureNameKind.LogAnalyticsWorkspace, "law"),
                    ["resourceGroupName"] = rg,
                    ["location"] = location,
                    ["retentionInDays"] = 30,
                    ["sku"] = new Dictionary<string, object?> { ["name"] = "PerGB2018" },
                    ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = $"{Name}-law" },
                },
            });
            lawName = $"${{{Id}Logs.name}}";
            lawId = $"${{{Id}Logs.id}}";
            lawCustomerId = $"${{{Id}Logs.customerId}}";
            lawResourceGroup = rg;
        }

        if (!existing) program.Variables[$"{Id}LogKeys"] = new Dictionary<string, object?>
        {
            ["fn::invoke"] = new Dictionary<string, object?>
            {
                ["function"] = "azure-native:operationalinsights:getSharedKeys",
                ["arguments"] = new Dictionary<string, object?>
                {
                    ["resourceGroupName"] = lawResourceGroup,
                    ["workspaceName"] = lawName,
                },
            },
        };

        // Container registry: the environment's own (upstream '{name}-acr') unless one was supplied.
        if (Registry is null)
        {
            program.AddInfraResource($"{Id}Registry", "azure-native:containerregistry:Registry", new()
            {
                ["type"] = "azure-native:containerregistry:Registry",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["registryName"] = NameFor(AzureNameKind.ContainerRegistry, "acr"),
                    ["resourceGroupName"] = rg,
                    ["location"] = location,
                    ["sku"] = new Dictionary<string, object?> { ["name"] = "Basic" },
                    ["adminUserEnabled"] = false,
                    ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = $"{Name}-acr" },
                },
            });
        }

        // Pull identity: the environment's own managed identity (upstream '{name}-mi') unless one was supplied.
        if (PullIdentity is null)
        {
            program.AddInfraResource($"{Id}Identity", "azure-native:managedidentity:UserAssignedIdentity", new()
            {
                ["type"] = "azure-native:managedidentity:UserAssignedIdentity",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["resourceName"] = NameFor(AzureNameKind.UserAssignedIdentity, "mi"),
                    ["resourceGroupName"] = rg,
                    ["location"] = location,
                    ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = $"{Name}-mi" },
                },
            });
        }

        if (AcrPullRoleAssignmentEnabled)
            program.AddRoleAssignment($"{Id}AcrPull", $"${{{IdentityRef}.principalId}}", AcrPullRoleId, $"${{{RegistryRef}.id}}");

        if (existing)
            AddExistingLookup(program, rg);
        else
        {
        var properties = new Dictionary<string, object?>
        {
            ["environmentName"] = NameFor(AzureNameKind.ContainerAppsEnvironment),
            ["resourceGroupName"] = rg,
            ["location"] = location,
            ["appLogsConfiguration"] = new Dictionary<string, object?>
            {
                ["destination"] = "log-analytics",
                ["logAnalyticsConfiguration"] = new Dictionary<string, object?>
                {
                    ["customerId"] = lawCustomerId,
                    ["sharedKey"] = $"${{{Id}LogKeys.primarySharedKey}}",
                },
            },
            ["workloadProfiles"] = new List<object?>
            {
                new Dictionary<string, object?> { ["name"] = "consumption", ["workloadProfileType"] = "Consumption" },
            },
            ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = Name },
        };

        // VNet integration: WithDelegatedSubnet (Pulumi.Azure.Network) supplies the infrastructure subnet.
        var subnet = Annotations.OfType<PulumiDelegatedSubnetAnnotation>().LastOrDefault()?.Subnet;
        if (subnet is not null)
        {
            // WithDelegatedSubnet checks this too, but the delegations can be changed after it (AddLoadBalancer on AKS replaces them).
            var service = ((IPulumiDelegatedSubnetResource)this).DelegatedSubnetServiceName;
            if (subnet.Delegations.Count != 1 || !string.Equals(subnet.Delegations[0].ServiceName, service, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"The subnet '{subnet.Name}' of '{Name}' must be delegated to '{service}' only, but is delegated to '{string.Join("', '", subnet.Delegations.Select(d => d.ServiceName))}'. Use a separate subnet for each service.");
            properties["vnetConfiguration"] = new Dictionary<string, object?> { ["infrastructureSubnetId"] = subnet.IdExpression };
        }

        // Private Link from Front Door (WithAzureFrontDoorPrivateLink) or a private endpoint (AddPrivateEndpoint): the environment is
        // only reachable privately. Azure requires a workload-profiles environment (as created here) for private endpoints.
        if (Annotations.OfType<PulumiPrivateLinkTargetAnnotation>().Any() || HasPrivateEndpoint(ctx.Model))
        {
            properties["publicNetworkAccess"] = "Disabled";
        }

        program.AddInfraResource(Id, "azure-native:app:ManagedEnvironment", new()
        {
            ["type"] = "azure-native:app:ManagedEnvironment",
            ["properties"] = properties,
        });

        if (DashboardEnabled)
        {
            program.Resources[$"{Id}Dashboard"] = new Dictionary<string, object?>
            {
                ["type"] = "azure-native:app:DotNetComponent",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["name"] = "aspire-dashboard",
                    ["componentType"] = "AspireDashboard",
                    ["environmentName"] = $"${{{Id}.name}}",
                    ["resourceGroupName"] = rg,
                },
            };
        }
        }

        // Outputs mirror the upstream Bicep outputs (AZURE_CONTAINER_APPS_ENVIRONMENT_*, AZURE_CONTAINER_REGISTRY_*, AZURE_LOG_ANALYTICS_*).
        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";
        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        program.Outputs[$"{Id}DefaultDomain"] = $"${{{Id}.defaultDomain}}";
        program.Outputs[$"{Id}Location"] = existing ? $"${{{Id}.location}}" : location;
        program.Outputs[$"{Id}ResourceGroup"] = existing ? ExistingEnvironmentResourceGroup ?? rg : rg;
        program.Outputs[$"{Id}SubscriptionId"] = PulumiAzureProgramExtensions.SubscriptionId;
        program.Outputs[$"{Id}RegistryName"] = $"${{{RegistryRef}.name}}";
        program.Outputs[$"{Id}RegistryLoginServer"] = $"${{{RegistryRef}.loginServer}}";
        program.Outputs[$"{Id}RegistryManagedIdentityId"] = $"${{{IdentityRef}.id}}";
        if (!existing)
        {
            program.Outputs[$"{Id}LogAnalyticsWorkspaceName"] = lawName;
            program.Outputs[$"{Id}LogAnalyticsWorkspaceId"] = lawId;
        }

        foreach (var r in ctx.Model.GetComputeResources().Where(IsTargeted))
        {
            using var appScope = program.BeginResource(r);
            var job = r.Annotations.OfType<PulumiContainerAppJobAnnotation>().LastOrDefault();
            program.AddAppResource(AppId(r), await BuildContainerAppAsync(program, r, job, stack, rg, ctx.ExecutionContext, ctx.Logger, existing, ctx.CancellationToken));
        }

        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
    }

    private static void RequireSameStack(PulumiAzureResource? other, PulumiStackResource stack, string what)
    {
        if (other?.Stack is { } s && s != stack)
            throw new InvalidOperationException(
                $"The {what} '{other.Name}' is in Pulumi stack '{s.Name}', but the Container Apps environment is in '{stack.Name}'; they must share a stack.");
    }

    private static string AppId(IResource r) => AppId(r.Name);

    /// <summary>Program id of the container app or job emitted for the compute resource with the given Aspire name.</summary>
    internal static string AppId(string computeResourceName) => PulumiAzureProgramExtensions.ToPulumiId(computeResourceName) + "App";

    private static List<EndpointAnnotation> HttpEndpoints(IResource r) =>
        r.TryGetEndpoints(out var eps) ? eps.Where(e => e.UriScheme is "http" or "https").ToList() : [];

    private static int IngressTargetPort(List<EndpointAnnotation> httpEndpoints) => httpEndpoints.FirstOrDefault()?.TargetPort ?? 8080;

    /// <summary>Resolves the environment variables of a compute resource into the container's <c>env</c> entries.</summary>
    /// <remarks>
    /// A secret parameter, or a value read from a secret stack output, is returned as a <c>secretRef</c> to an entry added to <paramref name="secrets"/>
    /// (the app's <c>configuration.secrets</c>), whose value <paramref name="program"/> holds as secret config.
    /// </remarks>
    internal async Task<List<object?>> BuildEnvironmentAsync(
        IResource r, DistributedApplicationExecutionContext executionContext, ILogger logger, PulumiStackResource? stack,
        PulumiProgram program, List<object?> secrets, CancellationToken cancellationToken)
    {
        // Also catches secrets an environment callback reads itself.
        using var resourceSecrets = PulumiSecretScope.Begin();
        var envVars = new Dictionary<string, object>();
        var envContext = new EnvironmentCallbackContext(executionContext, r, envVars, cancellationToken);
        foreach (var a in r.Annotations.OfType<EnvironmentCallbackAnnotation>())
            await a.Callback(envContext);

        var targetPort = IngressTargetPort(HttpEndpoints(r));
        var env = new List<object?>();
        foreach (var (key, value) in envVars)
        {
            // Endpoint-reference ports can't be resolved at publish time; the container app listens on the ingress target port (and its other http ports).
            if (key is "HTTP_PORTS")
            {
                env.Add(new Dictionary<string, object?> { ["name"] = key, ["value"] = ComputeContainer.HttpPorts(r, targetPort, e => e.TargetPort ?? targetPort) });
                continue;
            }

            // Aspire's own listener settings for the app's endpoints (references to its own target ports). TLS ends at the ingress,
            // which forwards plain HTTP to one target port, so the container must not be told to bind HTTPS, or several Kestrel
            // endpoints, there; the app keeps its own configuration. Literal values set by the AppHost author pass through.
            if (value is not string && ComputeContainer.IsListenerSetting(key)) continue;

            string? resolved;
            // Set when the secret parts of a value that also reads an endpoint are replaced by config expressions.
            var substituted = false;
            string PassAsSecret(string secretValue)
            {
                substituted = true;
                return program.AddSecretValue(AppId(r) + key, secretValue);
            }
            using var valueSecrets = PulumiSecretScope.Begin();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(PulumiDeferral.ValueTimeout);
                resolved = await ResolveValueAsync(value, program, PassAsSecret, timeout.Token);
            }
            catch (Exception e) when (e is not PulumiStackNotBoundException && (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
            {
                // Outputs of infrastructure that doesn't exist yet resolve after the provision pass, when deploy regenerates the program.
                program.DeferEnvironmentVariable(logger, stack, key, r.Name, e);
                continue;
            }

            if (resolved is null) continue;
            var secret = substituted || valueSecrets.ReadSecret || resourceSecrets.ContainsSecret(resolved) || program.HoldsSecretParameter(value, resolved);
            if (!secret || resolved.Length == 0)
            {
                var text = ReferencesEnvironmentEndpoint(value) ? EscapeAroundExpressions(resolved) : ComputeContainer.EscapeLiteral(resolved);
                env.Add(new Dictionary<string, object?> { ["name"] = key, ["value"] = text });
                continue;
            }

            // Config values are not interpolated, so an endpoint expression must not end up inside one: only the secrets
            // in such a value become config, including any written into the expression as text.
            var interpolated = substituted || (resolved.Contains("${", StringComparison.Ordinal) && ReferencesEnvironmentEndpoint(value));
            var secretValue = interpolated
                ? EscapeAroundExpressions(program.AddSecretValuesWithin(AppId(r) + key, resolved, resourceSecrets))
                : program.AddSecretValue(AppId(r) + key, resolved);
            var secretName = SecretName(key, secrets);
            secrets.Add(new Dictionary<string, object?> { ["name"] = secretName, ["value"] = secretValue });
            env.Add(new Dictionary<string, object?> { ["name"] = key, ["secretRef"] = secretName });
        }

        // The app runs as the environment's user-assigned identity; DefaultAzureCredential only picks it when told its client id.
        if (AcrPullRoleAssignmentEnabled && !envVars.ContainsKey("AZURE_CLIENT_ID"))
            env.Add(new Dictionary<string, object?> { ["name"] = "AZURE_CLIENT_ID", ["value"] = $"${{{IdentityRef}.clientId}}" });

        return env;
    }

    /// <summary>
    /// Resolves the command-line arguments of a compute resource. Container Apps has no secret references for arguments, so a secret
    /// one is passed as secret config: it is not in the generated files and encrypted in the state, but readable on the container app.
    /// </summary>
    private async Task<List<object?>?> BuildArgumentsAsync(
        IResource r, DistributedApplicationExecutionContext executionContext, ILogger logger, PulumiStackResource? stack, PulumiProgram program,
        CancellationToken cancellationToken)
    {
        // Also catches secrets an argument callback reads itself.
        using var resourceSecrets = PulumiSecretScope.Begin();
        return await ComputeContainer.ArgumentsAsync(r, executionContext, logger, stack, async (value, ct) =>
        {
            var name = AppId(r) + "Arg";
            var substituted = false;
            using var secrets = PulumiSecretScope.Begin();
            var resolved = await ResolveValueAsync(value, program, secret =>
            {
                substituted = true;
                return program.AddSecretValue(name, secret);
            }, ct);
            if (string.IsNullOrEmpty(resolved)) return resolved;
            var secret = substituted || secrets.ReadSecret || resourceSecrets.ContainsSecret(resolved) || program.HoldsSecretParameter(value, resolved);
            if (!substituted && !ReferencesEnvironmentEndpoint(value))
                return secret ? program.AddSecretValue(name, resolved) : ComputeContainer.EscapeLiteral(resolved);
            // The value keeps expressions of this program (the environment's domain, secret config); any other '${' is literal text.
            if (secret) resolved = program.AddSecretValuesWithin(name, resolved, resourceSecrets);
            return EscapeAroundExpressions(resolved);
        }, cancellationToken);
    }

    // Escapes the literal "${" of a value that also holds expressions of this program: the environment's domain and secret config.
    private string EscapeAroundExpressions(string value) =>
        Regex.Replace(value, $@"\$(?=[${{])(?!\{{(?:{Id}\.defaultDomain|aspireSecret[A-Za-z0-9]+)\}})", "$$$$");

    // Container Apps secret names are lower-case letters, digits and '-', starting and ending with a letter or digit.
    private static string SecretName(string key, List<object?> secrets)
    {
        var name = string.Join('-', new string([.. key.Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ')])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length == 0) name = "secret";
        var unique = name;
        for (var i = 2; secrets.Any(s => (string?)((Dictionary<string, object?>)s!)["name"] == unique); i++)
            unique = $"{name}-{i}";
        return unique;
    }

    /// <summary>
    /// Resolves an environment value. Endpoints of container apps in this environment (service discovery from
    /// <c>WithReference(project)</c>, <c>GetEndpoint(...)</c>) have no allocated address at publish time, so they are mapped to the
    /// app's ingress address the way the official Container Apps publisher does; everything else resolves through its value provider.
    /// </summary>
    private async Task<string?> ResolveValueAsync(object value, PulumiProgram program, Func<string, string> passAsSecret, CancellationToken cancellationToken)
    {
        Task<string?> Resolve(object inner) => ResolveValueAsync(inner, program, passAsSecret, cancellationToken);

        switch (value)
        {
            case string s:
                return s;
            case EndpointReference ep when TryGetEndpointValue(ep.Property(EndpointProperty.Url), out var url):
                return url;
            case EndpointReferenceExpression epExpr when TryGetEndpointValue(epExpr, out var endpointValue):
                return endpointValue;
            case ConnectionStringReference cs when ReferencesEnvironmentEndpoint(cs):
                return await Resolve(cs.Resource.ConnectionStringExpression);
            case IResourceWithConnectionString withConnectionString when ReferencesEnvironmentEndpoint(withConnectionString):
                return await Resolve(withConnectionString.ConnectionStringExpression);
            case ReferenceExpression { IsConditional: true } conditional when ReferencesEnvironmentEndpoint(conditional):
                var condition = await Resolve(conditional.Condition!);
                return await Resolve(
                    string.Equals(condition, conditional.MatchValue, StringComparison.OrdinalIgnoreCase) ? conditional.WhenTrue! : conditional.WhenFalse!);
            case ReferenceExpression { IsConditional: false } expr when ReferencesEnvironmentEndpoint(expr) && CanFormat(expr):
                var args = new object?[expr.ValueProviders.Count];
                for (var i = 0; i < args.Length; i++)
                {
                    var provider = expr.ValueProviders[i];
                    using var argSecrets = PulumiSecretScope.Begin();
                    var arg = await Resolve(provider);
                    var format = expr.StringFormats[i];
                    if (ReferencesEnvironmentEndpoint(provider))
                    {
                        // The domain is an expression that Pulumi fills in, and needs no escaping itself.
                        args[i] = arg is null || format is null
                            ? arg
                            : string.Join(DefaultDomainExpression, arg.Split(DefaultDomainExpression).Select(part => ComputeContainer.Format(part, format)));
                        continue;
                    }
                    var formatted = ComputeContainer.Format(arg, format);
                    args[i] = arg is { Length: > 0 } && (argSecrets.ReadSecret || program.HoldsSecretParameter(provider, arg))
                        ? passAsSecret(formatted!)
                        : formatted;
                }
                return string.Format(CultureInfo.InvariantCulture, expr.Format, args);
            case IValueProvider p:
                await ComputeContainer.ThrowIfUnmappedAsync(p, cancellationToken);
                return await p.GetValueAsync(cancellationToken);
            default:
                return value.ToString();
        }
    }

    private string DefaultDomainExpression => $"${{{Id}.defaultDomain}}";

    /// <summary>
    /// Whether the format specifiers of an expression can be applied here. A nested expression with an endpoint can also hold
    /// secret config expressions, whose values can't be escaped at publish time.
    /// </summary>
    private bool CanFormat(ReferenceExpression expr) =>
        expr.ValueProviders.Zip(expr.StringFormats).All(p => p.Second is null ||
            (ComputeContainer.CanFormat(p.Second) && (p.First is EndpointReference or EndpointReferenceExpression || !ReferencesEnvironmentEndpoint(p.First))));

    /// <summary>Whether an expression (at any depth) reads an endpoint of a container app in this environment.</summary>
    private bool ReferencesEnvironmentEndpoint(object? value) => value switch
    {
        EndpointReference ep => TryGetEndpointValue(ep.Property(EndpointProperty.Url), out _),
        EndpointReferenceExpression epExpr => TryGetEndpointValue(epExpr, out _),
        ParameterResource => false, // a connection string parameter's expression is itself
        ConnectionStringReference cs => ReferencesEnvironmentEndpoint(cs.Resource),
        IResourceWithConnectionString withConnectionString => ReferencesEnvironmentEndpoint(withConnectionString.ConnectionStringExpression),
        ReferenceExpression { IsConditional: true } c =>
            ReferencesEnvironmentEndpoint(c.Condition) || ReferencesEnvironmentEndpoint(c.WhenTrue) || ReferencesEnvironmentEndpoint(c.WhenFalse),
        ReferenceExpression expr => expr.ValueProviders.Any(ReferencesEnvironmentEndpoint),
        _ => false,
    };

    /// <summary>
    /// The publish-time value of an endpoint property of a container app in this environment, as the official Container Apps
    /// publisher maps it. HTTP(S) endpoints go through the app's ingress, which serves HTTPS on 443 (HTTP endpoints are upgraded;
    /// the ingress has <c>allowInsecure: false</c>): <c>{app}.internal.{defaultDomain}</c> for internal ingress and
    /// <c>{app}.{defaultDomain}</c> for external. Other endpoints are addressed by app name and port. False when the endpoint is not
    /// one this environment deploys (another compute environment, a job, an unknown endpoint), leaving it to its own value provider.
    /// </summary>
    /// <summary>The Pulumi expression of the host (<c>{app}.${environment.defaultDomain}</c>) an http(s) endpoint of a container app in this environment is served on; false for anything else (a job, a missing endpoint). The caller has established that the resource is deployed to this environment.</summary>
    public bool TryGetEndpointHost(EndpointReference endpoint, out string? host) =>
        TryGetEndpointValue(endpoint.Property(EndpointProperty.Host), out host, assumeTargeted: true);

    internal bool TryGetEndpointValue(EndpointReferenceExpression reference, out string? value, bool assumeTargeted = false)
    {
        value = null;
        var endpoint = reference.Endpoint;
        var target = endpoint.Resource;
        if (!(assumeTargeted || IsTargeted(target)) || !endpoint.Exists || target.Annotations.OfType<PulumiContainerAppJobAnnotation>().Any()) return false;

        var annotation = endpoint.EndpointAnnotation;
        var host = ContainerAppName(target.Name);
        var httpEndpoints = HttpEndpoints(target);
        var isHttpIngress = annotation.UriScheme is "http" or "https";

        string scheme;
        int? port, targetPort;
        if (isHttpIngress)
        {
            var domain = DefaultDomainExpression;
            host = httpEndpoints.Any(e => e.IsExternal) ? $"{host}.{domain}" : $"{host}.internal.{domain}";
            // An endpoint with its own target port keeps it, though only the ingress target port is reachable through the ingress.
            (scheme, port, targetPort) = ("https", 443, annotation.TargetPort ?? IngressTargetPort(httpEndpoints));
        }
        else
        {
            (scheme, port, targetPort) = (annotation.UriScheme, annotation.Port ?? annotation.TargetPort, annotation.TargetPort);
        }

        value = reference.Property switch
        {
            EndpointProperty.Url when isHttpIngress => $"{scheme}://{host}",
            EndpointProperty.Url when port is not null => $"{scheme}://{host}:{Port(port)}",
            EndpointProperty.Host or EndpointProperty.IPV4Host => host,
            EndpointProperty.Port when port is not null => Port(port),
            EndpointProperty.HostAndPort when port is not null => $"{host}:{Port(port)}",
            EndpointProperty.TargetPort when targetPort is not null => Port(targetPort),
            EndpointProperty.Scheme => scheme,
            EndpointProperty.TlsEnabled => isHttpIngress || annotation.TlsEnabled ? bool.TrueString : bool.FalseString,
            _ => null,
        };
        return value is not null;

        static string Port(int? p) => p!.Value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The scale settings of an app: those of <c>PublishAsPulumiContainerApp</c>, otherwise a fixed number of replicas (<c>WithReplicas</c>, 1 by default).</summary>
    private static Dictionary<string, object?> BuildScale(IResource r, string? identity)
    {
        var configured = r.Annotations.OfType<PulumiContainerAppScaleAnnotation>().LastOrDefault()?.Scale;
        var replicas = r.GetReplicaCount();
        var scale = configured?.ToProgram(identity)
            ?? new Dictionary<string, object?> { ["minReplicas"] = replicas, ["maxReplicas"] = Math.Max(1, replicas) };
        // Without a maximum Azure allows 10 replicas, which can't be below the minimum.
        if (configured?.MaxReplicas is null && scale["maxReplicas"] is <= 10 && r.Annotations.OfType<PulumiContainerAppCustomizationAnnotation>().Any(a => a.RemovesDefaultMaxReplicas))
            scale.Remove("maxReplicas");
        return scale;
    }

    internal async Task<Dictionary<string, object?>> BuildContainerAppAsync(
        PulumiProgram program, IResource r, PulumiContainerAppJobAnnotation? job, PulumiStackResource stack, string rg, DistributedApplicationExecutionContext executionContext,
        ILogger logger, bool existingEnvironment, CancellationToken cancellationToken)
    {
        var appName = ContainerAppName(r.Name, job is not null);
        var imageName = r.Name.ToLowerInvariant();

        var httpEndpoints = HttpEndpoints(r);
        var targetPort = IngressTargetPort(httpEndpoints);
        var secrets = new List<object?>();
        var env = await BuildEnvironmentAsync(r, executionContext, logger, stack, program, secrets, cancellationToken);

        // Without the AcrPull assignment there is no pull identity: no registries auth, no app identity, no dependsOn.
        var pullAuth = AcrPullRoleAssignmentEnabled;
        var registries = new List<object?>
        {
            new Dictionary<string, object?>
            {
                ["server"] = $"${{{RegistryRef}.loginServer}}",
                ["identity"] = $"${{{IdentityRef}.id}}",
            },
        };

        var container = new Dictionary<string, object?>
        {
            ["name"] = appName,
            ["image"] = ComputeContainer.PrebuiltImage(r) ?? $"${{{RegistryRef}.loginServer}}/{imageName}:{TagFor(stack)}",
            ["env"] = env,
        };
        if (ComputeContainer.Entrypoint(r) is { } command) container["command"] = command;
        if (await BuildArgumentsAsync(r, executionContext, logger, stack, program, cancellationToken) is { } arguments) container["args"] = arguments;
        var probes = ComputeContainer.EndpointProbes(r).Where(p => p.EndpointReference.EndpointAnnotation.UriScheme is "http" or "https").Select(p =>
        {
            var probe = ComputeContainer.Probe(p, ComputeContainer.ProbeTarget(
                r, p.EndpointReference.EndpointAnnotation, e => e.TargetPort ?? targetPort, targetPort, tlsEndsBefore: true));
            probe["type"] = p.Type.ToString();
            return (object?)probe;
        }).ToList();
        // Jobs get none, as upstream: they run to completion and have no ingress.
        if (probes.Count > 0 && job is null) container["probes"] = probes;
        foreach (var mount in r.Annotations.OfType<ContainerMountAnnotation>())
            logger.LogWarning("The {Type} mounted at '{Target}' of {Resource} is not supported on Container Apps yet and is ignored: the app starts without it, and what it writes there is lost on a restart.",
                mount.Type == ContainerMountType.Volume ? "volume" : "bind mount", mount.Target, r.Name);

        var identity = new Dictionary<string, object?>
        {
            ["type"] = "UserAssigned",
            ["userAssignedIdentities"] = new List<object?> { $"${{{IdentityRef}.id}}" },
        };

        var options = new Dictionary<string, object?>
        {
            ["dependsOn"] = new List<object?> { $"${{{Id}AcrPull}}" },
        };

        if (job is not null)
        {
            // Container Apps job (upstream PublishAsAzureContainerAppJob / PublishAsScheduledAzureContainerAppJob).
            var configuration = new Dictionary<string, object?>
            {
                ["triggerType"] = job.EventScale is not null ? "Event" : job.CronExpression is null ? "Manual" : "Schedule",
                ["replicaTimeout"] = 1800,
            };
            if (pullAuth) configuration["registries"] = registries;
            if (secrets.Count > 0) configuration["secrets"] = secrets;
            if (job.EventScale is { } events)
            {
                configuration["eventTriggerConfig"] = new Dictionary<string, object?>
                {
                    ["parallelism"] = 1,
                    ["replicaCompletionCount"] = 1,
                    ["scale"] = events.ToProgram(pullAuth ? $"${{{IdentityRef}.id}}" : null),
                };
            }
            else if (job.CronExpression is not null)
            {
                configuration["scheduleTriggerConfig"] = new Dictionary<string, object?>
                {
                    ["cronExpression"] = job.CronExpression,
                    ["parallelism"] = 1,
                    ["replicaCompletionCount"] = 1,
                };
            }
            else
            {
                configuration["manualTriggerConfig"] = new Dictionary<string, object?> { ["parallelism"] = 1, ["replicaCompletionCount"] = 1 };
            }

            var jobResource = new Dictionary<string, object?>
            {
                ["type"] = "azure-native:app:Job",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["jobName"] = appName,
                    ["resourceGroupName"] = rg,
                    ["environmentId"] = $"${{{Id}.id}}",
                    ["configuration"] = configuration,
                    ["template"] = new Dictionary<string, object?> { ["containers"] = new List<object?> { container } },
                },
            };
            if (pullAuth)
            {
                ((Dictionary<string, object?>)jobResource["properties"]!)["identity"] = identity;
                jobResource["options"] = options;
            }
            if (existingEnvironment) ((Dictionary<string, object?>)jobResource["properties"]!)["location"] = $"${{{Id}.location}}";
            return jobResource;
        }

        var appConfiguration = new Dictionary<string, object?>
        {
            ["activeRevisionsMode"] = "Single",
        };
        if (pullAuth) appConfiguration["registries"] = registries;
        if (secrets.Count > 0) appConfiguration["secrets"] = secrets;
        // As upstream: the platform keeps the data protection keys of a .NET app, across restarts, revisions and replicas.
        if (r is ProjectResource or IDotnetProgramResource)
            appConfiguration["runtime"] = new Dictionary<string, object?>
            {
                ["dotnet"] = new Dictionary<string, object?> { ["autoConfigureDataProtection"] = true },
            };

        if (httpEndpoints.Count > 0)
        {
            appConfiguration["ingress"] = new Dictionary<string, object?>
            {
                ["external"] = httpEndpoints.Any(e => e.IsExternal),
                ["targetPort"] = targetPort,
                ["transport"] = "auto",
                ["allowInsecure"] = false,
            };
        }

        var app = new Dictionary<string, object?>
        {
            ["type"] = "azure-native:app:ContainerApp",
            ["properties"] = new Dictionary<string, object?>
            {
                ["containerAppName"] = appName,
                ["resourceGroupName"] = rg,
                ["managedEnvironmentId"] = $"${{{Id}.id}}",
                ["configuration"] = appConfiguration,
                ["template"] = new Dictionary<string, object?>
                {
                    ["containers"] = new List<object?> { container },
                    ["scale"] = BuildScale(r, pullAuth ? $"${{{IdentityRef}.id}}" : null),
                },
            },
        };
        if (pullAuth)
        {
            ((Dictionary<string, object?>)app["properties"]!)["identity"] = identity;
            app["options"] = options;
        }

        // An app must live in its environment's region, which may differ from the stack's.
        if (existingEnvironment) ((Dictionary<string, object?>)app["properties"]!)["location"] = $"${{{Id}.location}}";

        // Integrations (e.g. Azure Functions: kind=functionapp) tailor the generated container app.
        foreach (var customize in r.Annotations.OfType<PulumiContainerAppCustomizationAnnotation>())
            customize.Configure(app);
        return app;
    }
}

/// <summary>Marks a compute resource to be deployed as a Container Apps job (see <c>PublishAsPulumiContainerAppJob</c>).</summary>
/// <param name="CronExpression">Cron schedule for a scheduled job; null for a manually-triggered job.</param>
public sealed record PulumiContainerAppJobAnnotation(string? CronExpression) : IResourceAnnotation
{
    /// <summary>The rules that start an event-triggered job; null for other jobs.</summary>
    public PulumiContainerAppJobScale? EventScale { get; init; }
}

/// <summary>Deployment target that represents the container app (or job) Pulumi creates for a compute resource.</summary>
public sealed class PulumiContainerAppResource(string name, IResource targetResource) : Resource(name)
{
    public IResource TargetResource { get; } = targetResource;
}
