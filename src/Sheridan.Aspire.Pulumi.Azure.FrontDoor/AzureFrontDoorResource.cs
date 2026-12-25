using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Sheridan.Aspire.Pulumi.Azure.FrontDoor;

/// <summary>
/// An Azure Front Door (Standard_AzureFrontDoor) profile provisioned by Pulumi (azure-native), mirroring
/// Aspire.Hosting.Azure.FrontDoor's Bicep: a global <c>cdn:Profile</c> and, per origin added with WithOrigin, an
/// <c>AFDEndpoint</c>, <c>AFDOriginGroup</c> (health probe + load balancing 4/3/50), <c>AFDOrigin</c> and a <c>/*</c> <c>Route</c>
/// (HttpsOnly forwarding, HTTPS redirect, linked to the default domain). Origins must be deployed to a compute
/// environment in the same Pulumi stack.
/// </summary>
public sealed class AzureFrontDoorResource(string name) : PulumiAzureResource(name), IPulumiExistingResource
{
    /// <summary>Name of an existing Front Door profile (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, it is looked up instead of created.</summary>
    public string? ExistingProfileName { get; internal set; }

    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingProfileName = name;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    internal List<IResourceWithEndpoints> Origins { get; } = [];

    internal static string OriginKey(string originName) => PulumiAzureProgramExtensions.ToPulumiId(originName);
    internal string EndpointId(string originName) => $"{Id}{OriginKey(originName)}Endpoint";
    internal string OriginGroupId(string originName) => $"{Id}{OriginKey(originName)}OriginGroup";
    internal string OriginId(string originName) => $"{Id}{OriginKey(originName)}Origin";
    internal string RouteId(string originName) => $"{Id}{OriginKey(originName)}Route";

    /// <summary>
    /// The Azure resource ID of the Front Door profile (the equivalent of upstream's <c>Id</c>; named differently because
    /// <c>Id</c> is this resource's Pulumi identifier). Use it for dependent resources such as diagnostic settings.
    /// </summary>
    public PulumiOutputReference IdOutputReference =>
        Output("Id");

    /// <summary>The endpoint URL (<c>https://*.azurefd.net</c>) serving the named origin (its Aspire resource name).</summary>
    public PulumiOutputReference GetEndpointUrl(string originResourceName) =>
        Output($"{OriginKey(originResourceName)}EndpointUrl");

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string rg, string location)
    {
        var privateLinkEnvs = Origins.Select(o => (Origin: o, Env: PrivateLinkEnvironment(o))).Where(x => x.Env is not null).ToDictionary(x => x.Origin.Name, x => x.Env!);

        if (ExistingProfileName is { } existing)
            AddExistingLookup(program, Id, "azure-native:cdn:getProfile", "Front Door profile",
                new() { ["resourceGroupName"] = rg, ["profileName"] = existing });
        else
            program.Resources[Id] = new Dictionary<string, object?>
        {
            ["type"] = "azure-native:cdn:Profile",
            ["properties"] = new Dictionary<string, object?>
            {
                ["profileName"] = NameFor(AzureNameKind.FrontDoorProfile),
                ["resourceGroupName"] = rg,
                ["location"] = "Global",
                ["sku"] = new Dictionary<string, object?> { ["name"] = privateLinkEnvs.Count > 0 ? "Premium_AzureFrontDoor" : "Standard_AzureFrontDoor" },
                ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = Name },
            },
        };

        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";

        foreach (var origin in Origins)
        {
            using var originScope = program.BeginResource(origin);
            var (host, probePath) = ResolveOrigin(origin);

            var profileName = $"${{{Id}.name}}";
            program.Resources[EndpointId(origin.Name)] = new Dictionary<string, object?>
            {
                ["type"] = "azure-native:cdn:AFDEndpoint",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["resourceGroupName"] = rg,
                    ["profileName"] = profileName,
                    ["endpointName"] = NameForChild(AzureNameKind.FrontDoorEndpoint, origin.Name),
                    ["location"] = "Global",
                },
            };
            program.Resources[OriginGroupId(origin.Name)] = new Dictionary<string, object?>
            {
                ["type"] = "azure-native:cdn:AFDOriginGroup",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["resourceGroupName"] = rg,
                    ["profileName"] = profileName,
                    ["originGroupName"] = AzureNaming.ComposeScoped(AzureNameKind.FrontDoorOriginGroup, origin.Name),
                    // Over HTTPS whatever the endpoint's scheme, as the route forwards: Container Apps and App Service answer HTTP
                    // with a redirect. And with GET, as the app's own probes: Front Door's default is HEAD, which an endpoint
                    // mapped for GET answers with 405. Either leaves the origin unhealthy.
                    ["healthProbeSettings"] = new Dictionary<string, object?> { ["probePath"] = probePath, ["probeProtocol"] = "Https", ["probeRequestType"] = "GET" },
                    ["loadBalancingSettings"] = new Dictionary<string, object?>
                    {
                        ["sampleSize"] = 4,
                        ["successfulSamplesRequired"] = 3,
                        ["additionalLatencyInMilliseconds"] = 50,
                    },
                },
            };
            var originProps = new Dictionary<string, object?>
                {
                    ["resourceGroupName"] = rg,
                    ["profileName"] = profileName,
                    ["originGroupName"] = $"${{{OriginGroupId(origin.Name)}.name}}",
                    ["originName"] = AzureNaming.ComposeScoped(AzureNameKind.FrontDoorOrigin, origin.Name),
                    ["hostName"] = host,
                    ["originHostHeader"] = host,
                };
            if (privateLinkEnvs.TryGetValue(origin.Name, out var plEnv))
            {
                var siteId = $"{OriginKey(origin.Name)}Site";
                // The private endpoint goes in the region of what it connects to, not in Front Door's. For Container Apps that is the environment's
                // configured value rather than its output, which Azure may spell differently and so change origins that are already right.
                var privateLinkLocation = plEnv is AzureContainerAppEnvironmentResource containerApps
                    ? program.AddLocation(containerApps.Location)
                    : $"${{{siteId}.location}}";
                originProps["enforceCertificateNameCheck"] = true;
                originProps["sharedPrivateLinkResource"] = new Dictionary<string, object?>
                {
                    // Container Apps: the shared environment. App Service: the origin's own site (Front Door can't target the plan).
                    ["privateLink"] = new Dictionary<string, object?> { ["id"] = plEnv is AzureAppServiceEnvironmentResource ? $"${{{siteId}.id}}" : $"${{{plEnv.Id}.id}}" },
                    ["groupId"] = plEnv is AzureAppServiceEnvironmentResource ? "sites" : "managedEnvironments",
                    ["privateLinkLocation"] = privateLinkLocation,
                    ["requestMessage"] = "Request access for Azure Front Door Private Link origin",
                };
            }
            program.Resources[OriginId(origin.Name)] = new Dictionary<string, object?>
            {
                ["type"] = "azure-native:cdn:AFDOrigin",
                ["properties"] = originProps,
            };
            program.Resources[RouteId(origin.Name)] = new Dictionary<string, object?>
            {
                ["type"] = "azure-native:cdn:Route",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["resourceGroupName"] = rg,
                    ["profileName"] = profileName,
                    ["endpointName"] = $"${{{EndpointId(origin.Name)}.name}}",
                    ["routeName"] = AzureNaming.ComposeScoped(AzureNameKind.FrontDoorRoute, origin.Name),
                    ["originGroup"] = new Dictionary<string, object?> { ["id"] = $"${{{OriginGroupId(origin.Name)}.id}}" },
                    ["patternsToMatch"] = new List<object?> { "/*" },
                    ["forwardingProtocol"] = "HttpsOnly",
                    ["linkToDefaultDomain"] = "Enabled",
                    ["httpsRedirect"] = "Enabled",
                },
                ["options"] = new Dictionary<string, object?> { ["dependsOn"] = new List<object?> { $"${{{OriginId(origin.Name)}}}" } },
            };
            program.Outputs[$"{Id}{OriginKey(origin.Name)}EndpointUrl"] = $"https://${{{EndpointId(origin.Name)}.hostName}}";
        }

        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        return Task.CompletedTask;
    }

    /// <summary>The Container Apps or App Service environment hosting the origin when it has a Private Link from this Front Door, else null.</summary>
    private PulumiAzureResource? PrivateLinkEnvironment(IResourceWithEndpoints origin) =>
        (origin.GetComputeEnvironment() ?? origin.Annotations.OfType<DeploymentTargetAnnotation>().Select(a => a.ComputeEnvironment).FirstOrDefault())
            is PulumiAzureResource and (AzureContainerAppEnvironmentResource or AzureAppServiceEnvironmentResource) and var env
        && env.Annotations.OfType<PulumiPrivateLinkTargetAnnotation>().Any(a => a.Source == this)
            ? env : null;

    /// <summary>Resolves the origin host (a Pulumi expression) and health probe path, as the official integration does.</summary>
    private static (string Host, string ProbePath) ResolveOrigin(IResourceWithEndpoints origin)
    {
        if (!origin.GetEndpoints().Any(e => e.EndpointAnnotation.UriScheme is "http" or "https" && e.EndpointAnnotation.IsExternal))
            throw new InvalidOperationException(
                $"Resource '{origin.Name}' does not have an external HTTP or HTTPS endpoint. Azure Front Door requires an origin to expose an external HTTP or HTTPS endpoint. Call .WithExternalHttpEndpoints() on the resource before adding it as an origin.");

        var env = origin.GetComputeEnvironment()
            ?? origin.Annotations.OfType<DeploymentTargetAnnotation>().Select(a => a.ComputeEnvironment).FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"Resource '{origin.Name}' does not have a compute environment. Ensure a compute environment (Azure Container Apps or App Service) is configured in the application model.");

        var key = PulumiAzureProgramExtensions.ToPulumiId(origin.Name);
        var host = env switch
        {
            AzureContainerAppEnvironmentResource => $"${{{key}App.configuration.ingress.fqdn}}",
            AzureAppServiceEnvironmentResource => $"${{{key}Site.defaultHostName}}",
            _ => throw new NotSupportedException(
                $"Compute environment '{env.Name}' ({env.GetType().Name}) is not supported as a Front Door origin host; use Azure Container Apps or App Service."),
        };

        var probe = origin.Annotations.OfType<EndpointProbeAnnotation>().OrderBy(p => p.Type == ProbeType.Liveness ? 0 : 1).FirstOrDefault();
        return (host, probe?.Path ?? "/");
    }
}
