using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Network;

namespace Sheridan.Aspire.Pulumi.Azure.ApiManagement;

/// <summary>
/// An Azure API Management service provisioned by Pulumi (azure-native), mirroring Aspire.Hosting.Azure.ApiManagement:
/// <c>Microsoft.ApiManagement/service</c> with a system-assigned identity, plus the APIs, operations, backends, policies,
/// products and named values declared beneath it.
/// </summary>
public sealed class AzureApiManagementResource(string name, AzureApiManagementOptions? options = null) : PulumiAzureResource(name), IPulumiPrivateEndpointTarget, IPulumiExistingResource
{
    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingServiceName = name;
        ExistingServiceResourceGroup = resourceGroupName;
        // Also marks a resource group as configured so none is created just for the lookup.
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    /// <summary>Options for a new service; null for a service that is only referenced via <c>AsExisting</c>.</summary>
    public AzureApiManagementOptions? Options { get; } = options;

    /// <summary>Name of an existing API Management service (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, the service itself is only looked up, never created or modified.</summary>
    public string? ExistingServiceName { get; internal set; }

    /// <summary>Resource group of the existing service (set by <c>AsExisting</c>); null means the resource group configured for this resource.</summary>
    public string? ExistingServiceResourceGroup { get; internal set; }

    /// <summary>VNet mode used with <c>WithDelegatedSubnet</c> (External when not set).</summary>
    public AzureApiManagementVirtualNetworkType? VirtualNetworkType { get; internal set; }

    /// <summary>Whether the gateway accepts public traffic (<c>publicNetworkAccess</c>); null leaves the service default.</summary>
    public bool? PublicNetworkAccess { get; internal set; }

    // IPulumiPrivateEndpointTarget: group 'Gateway', zone 'privatelink.azure-api.net'.
    string IPulumiAzureResourceWithId.IdExpression => $"${{{Id}.id}}";
    string IPulumiPrivateEndpointTarget.PrivateLinkGroupId => "Gateway";
    string IPulumiPrivateEndpointTarget.PrivateDnsZoneName => "privatelink.azure-api.net";

    internal List<AzureApiManagementApiResource> Apis { get; } = [];
    internal List<AzureApiManagementBackendResource> Backends { get; } = [];
    internal List<AzureApiManagementProductResource> Products { get; } = [];
    internal List<AzureApiManagementNamedValueResource> NamedValues { get; } = [];
    internal List<string> InboundStatements { get; } = [];
    internal string? PolicyXml { get; set; }

    internal PulumiOutputReference OutputRef(string suffix) =>
        Output(suffix);

    /// <summary>The gateway URL, e.g. <c>https://apim-xyz.azure-api.net</c>.</summary>
    public PulumiOutputReference GatewayUrl => OutputRef("GatewayUrl");
    public PulumiOutputReference NameOutput => OutputRef("Name");
    /// <summary>Principal id of the service's system-assigned identity (for role assignments on backend targets).</summary>
    /// <remarks>Not available for an existing service (its identity is not managed here) or when <see cref="AzureApiManagementOptions.SystemAssignedIdentity"/> is false.</remarks>
    public PulumiOutputReference PrincipalId =>
        ExistingServiceName is not null
            ? throw new InvalidOperationException($"'{Name}' is an existing API Management service; its principal id is not exposed.")
            : Options is { SystemAssignedIdentity: false }
                ? throw new InvalidOperationException($"'{Name}' has no system-assigned identity (AzureApiManagementOptions.SystemAssignedIdentity is false); its principal id is not exposed.")
                : OutputRef("PrincipalId");

    private static string Child(string parentId, string name)
    {
        var id = PulumiAzureProgramExtensions.ToPulumiId(name);
        return parentId + char.ToUpperInvariant(id[0]) + id[1..];
    }

    /// <summary>The parameters of a URL template: <c>{name}</c>, or <c>{*name}</c> for the rest of the path.</summary>
    internal static IEnumerable<string> TemplateParameterNames(string urlTemplate) =>
        Regex.Matches(urlTemplate, @"\{\*?([^{}]+)\}").Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// Wraps inbound statements (or a complete policy document) in a <c>policies</c> envelope. The service scope has no parent
    /// to inherit from: API Management rejects <c>&lt;base /&gt;</c> there, and the backend section has to forward the request itself.
    /// </summary>
    internal static string? BuildPolicy(string? complete, IReadOnlyList<string> inbound, bool serviceScope = false)
    {
        if (complete is not null) return complete;
        if (inbound.Count == 0) return null;
        var parent = serviceScope ? "" : "<base />";
        var backend = serviceScope ? "<forward-request />" : "<base />";
        return $"<policies><inbound>{parent}{string.Concat(inbound)}</inbound><backend>{backend}</backend><outbound>{parent}</outbound><on-error>{parent}</on-error></policies>";
    }

    /// <summary>The service-scope policy as an ARM deployment. The XML is a parameter, so ARM takes it literally.</summary>
    private static Dictionary<string, object?> ServicePolicyDeployment(string service, string xml) => new()
    {
        ["mode"] = "Incremental",
        ["parameters"] = new Dictionary<string, object?>
        {
            ["service"] = new Dictionary<string, object?> { ["value"] = service },
            ["policy"] = new Dictionary<string, object?> { ["value"] = xml },
        },
        ["template"] = new Dictionary<string, object?>
        {
            ["$schema"] = "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
            ["contentVersion"] = "1.0.0.0",
            ["parameters"] = new Dictionary<string, object?>
            {
                ["service"] = new Dictionary<string, object?> { ["type"] = "string" },
                ["policy"] = new Dictionary<string, object?> { ["type"] = "string" },
            },
            ["resources"] = new List<object?>
            {
                new Dictionary<string, object?>
                {
                    ["type"] = "Microsoft.ApiManagement/service/policies",
                    ["apiVersion"] = "2022-08-01",
                    ["name"] = "[concat(parameters('service'), '/policy')]",
                    ["properties"] = new Dictionary<string, object?> { ["format"] = "xml", ["value"] = "[parameters('policy')]" },
                },
            },
        },
    };

    /// <summary>Throws an <see cref="ArgumentException"/> unless <paramref name="xml"/> is one or more well-formed XML elements.</summary>
    internal static void ValidateFragment(string xml, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xml, paramName);
        try { XElement.Parse($"<r>{xml}</r>"); }
        catch (System.Xml.XmlException e) { throw new ArgumentException($"The policy is not well-formed XML: {e.Message}", paramName); }
    }

    /// <summary>The <c>azure-native:apimanagement:Api</c> properties; an OpenAPI document adds <c>format</c>/<c>value</c> and supplies the operations.</summary>
    internal static Dictionary<string, object?> ApiProperties(AzureApiManagementApiResource api)
    {
        var props = new Dictionary<string, object?>
        {
            ["apiId"] = api.ApiName,
            ["path"] = api.Path,
            ["displayName"] = api.DisplayName,
            ["protocols"] = new List<object?> { "https" },
            ["subscriptionRequired"] = api.SubscriptionRequired,
        };
        if (api.OpenApi is { } openApi)
        {
            var (format, value) = openApi.Resolve();
            props["format"] = format;
            // The document is escaped to stay literal in Pulumi YAML. Links are left untouched.
            props["value"] = format == "openapi-link" ? value : Provisioning.PulumiExpr.Literal(value);
        }
        return props;
    }

    /// <summary>Modeled operations; a routed API with neither modeled operations nor an OpenAPI document gets a wildcard proxy for every method.</summary>
    internal static IReadOnlyList<AzureApiManagementOperationResource> EffectiveOperations(AzureApiManagementApiResource api) =>
        api.Operations.Count > 0 || api.Backend is null || api.OpenApi is not null
            ? api.Operations
            : new[] { "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS" }.Select(m =>
                new AzureApiManagementOperationResource($"{api.Name}-{m.ToLowerInvariant()}", $"proxy-{m.ToLowerInvariant()}", m, "/*", $"Proxy {m}", api)).ToList();

    /// <summary>Emits the <c>getApiManagementService</c> lookup (under the service's id, so <c>${id}.name/.id/.gatewayUrl</c> resolve as for a created service) and returns the resource group the service and its children live in.</summary>
    internal string AddExistingLookup(PulumiProgram program, string rg)
    {
        if (ExistingServiceResourceGroup is null && !HasConfiguredResourceGroup)
            throw new InvalidOperationException(
                $"'{Name}' is an existing API Management service but no resource group is known. Pass resourceGroupName to AsExisting/PublishAsExisting, or add it with a resource group that is AsExisting.");
        rg = ExistingServiceResourceGroup ?? rg;
        program.Variables[Id] = new Dictionary<string, object?>
        {
            ["fn::invoke"] = new Dictionary<string, object?>
            {
                ["function"] = "azure-native:apimanagement:getApiManagementService",
                ["arguments"] = new Dictionary<string, object?> { ["resourceGroupName"] = rg, ["serviceName"] = ExistingServiceName },
            },
        };
        return rg;
    }

    /// <summary>The <c>ApiManagementService</c> properties, including VNet integration and public network access when configured.</summary>
    internal Dictionary<string, object?> ServiceProperties(AzureApiManagementOptions options, string rg, string location, PulumiSubnetResource? subnet)
    {
        var properties = new Dictionary<string, object?>
        {
            ["serviceName"] = NameFor(AzureNameKind.ApiManagementService),
            ["resourceGroupName"] = rg,
            ["location"] = location,
            ["publisherEmail"] = options.PublisherEmail,
            ["publisherName"] = options.PublisherName,
            ["sku"] = new Dictionary<string, object?> { ["name"] = options.Sku.ToString(), ["capacity"] = options.Capacity },
            ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = Name },
        };
        if (options.SystemAssignedIdentity)
            properties["identity"] = new Dictionary<string, object?> { ["type"] = "SystemAssigned" };

        if (subnet is null && VirtualNetworkType is not null)
            throw new InvalidOperationException($"'{Name}' sets a virtual network type but has no subnet; call WithDelegatedSubnet.");
        if (subnet is not null)
        {
            var type = VirtualNetworkType ?? AzureApiManagementVirtualNetworkType.External;
            ValidateVirtualNetworkSupport(options.Sku, type);
            properties["virtualNetworkType"] = type.ToString();
            properties["virtualNetworkConfiguration"] = new Dictionary<string, object?> { ["subnetResourceId"] = subnet.IdExpression };
        }
        if (PublicNetworkAccess is { } pna) properties["publicNetworkAccess"] = pna ? "Enabled" : "Disabled";
        return properties;
    }

    /// <summary>VNet integration needs Developer/Premium (External or Internal), PremiumV2 (External or Internal) or StandardV2 (External, outbound only).</summary>
    private void ValidateVirtualNetworkSupport(AzureApiManagementSku sku, AzureApiManagementVirtualNetworkType type)
    {
        var supported = sku switch
        {
            AzureApiManagementSku.Developer or AzureApiManagementSku.Premium or AzureApiManagementSku.PremiumV2 => true,
            AzureApiManagementSku.StandardV2 => type == AzureApiManagementVirtualNetworkType.External,
            _ => false,
        };
        if (!supported)
            throw new InvalidOperationException(
                $"'{Name}': the {sku} SKU does not support virtual network type {type}. Use Developer, Premium or PremiumV2 (External or Internal), or StandardV2 (External only).");
    }

    /// <summary>
    /// Private endpoints are unsupported on the Consumption and BasicV2 SKUs and on VNet-injected services. With <c>WithDelegatedSubnet</c>, only
    /// outbound integration (External on StandardV2 or PremiumV2) combines with one; on the classic tiers a subnet means injection.
    /// </summary>
    internal void ValidatePrivateEndpointSupport()
    {
        if (Options?.Sku is AzureApiManagementSku.Consumption or AzureApiManagementSku.BasicV2)
            throw new InvalidOperationException($"'{Name}': private endpoints are not supported on the {Options.Sku} SKU.");
        var outboundIntegration = Options?.Sku is AzureApiManagementSku.StandardV2 or AzureApiManagementSku.PremiumV2
            && (VirtualNetworkType ?? AzureApiManagementVirtualNetworkType.External) == AzureApiManagementVirtualNetworkType.External;
        if (!outboundIntegration && Annotations.OfType<PulumiDelegatedSubnetAnnotation>().Any())
            throw new InvalidOperationException(
                $"'{Name}': private endpoints are not supported on a service injected into a virtual network (WithDelegatedSubnet). Only outbound integration (StandardV2 or PremiumV2, External) can have both.");
    }

    private PulumiStackResource? _generating;

    protected override async Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string rg, string location)
    {
        if (context.Model.Resources.OfType<PulumiPrivateEndpointResource>().Any(e => ReferenceEquals(e.Target, this)))
            ValidatePrivateEndpointSupport();
        _generating = ResolveStack(context);
        var parameterValues = new Dictionary<ParameterResource, string>();
        foreach (var parameter in NamedValues.Select(nv => nv.Parameter).OfType<ParameterResource>().Distinct())
            parameterValues[parameter] = await parameter.GetValueAsync(context.CancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"'{Name}' has a named value from parameter '{parameter.Name}', which has no value.");
        Contribute(program, rg, location, parameterValues);
    }

    internal void Contribute(PulumiProgram program, string rg, string location, IReadOnlyDictionary<ParameterResource, string>? parameterValues = null)
    {
        var subnet = Annotations.OfType<PulumiDelegatedSubnetAnnotation>().LastOrDefault()?.Subnet;
        if (ExistingServiceName is not null && (subnet is not null || VirtualNetworkType is not null || PublicNetworkAccess is not null))
            throw new InvalidOperationException($"'{Name}' is an existing API Management service; its networking is not managed here (remove WithDelegatedSubnet/WithVirtualNetworkType/WithPublicNetworkAccess).");
        if (ExistingServiceName is not null)
            rg = AddExistingLookup(program, rg);
        else
        {
            var options = Options ?? throw new InvalidOperationException(
                $"'{Name}' needs AzureApiManagementOptions (publisher email and name) unless it is an existing service; pass them to AddPulumiAzureApiManagement or call AsExisting.");
            var properties = ServiceProperties(options, rg, location, subnet);
            // Named by the naming layer ({project}-{resource}-{stack}); override with WithAzureName.
            program.AddInfraResource(Id, "azure-native:apimanagement:ApiManagementService", new Dictionary<string, object?>
            {
                ["type"] = "azure-native:apimanagement:ApiManagementService",
                ["properties"] = properties,
            });

            // Not null-safe in Pulumi YAML (a missing identity fails the update), so only emitted when the identity is requested.
            if (options.SystemAssignedIdentity)
                program.Outputs[$"{Id}PrincipalId"] = $"${{{Id}.identity.principalId}}";
        }

        var service = $"${{{Id}.name}}";
        program.Outputs[$"{Id}GatewayUrl"] = $"${{{Id}.gatewayUrl}}";
        program.Outputs[$"{Id}Name"] = service;
        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";

        Dictionary<string, object?> Props(Dictionary<string, object?> extra)
        {
            var p = new Dictionary<string, object?> { ["resourceGroupName"] = rg, ["serviceName"] = service };
            foreach (var (k, v) in extra) p[k] = v;
            return p;
        }
        // What is under a service that is destroyed goes with it. Deleting each first can fail: Azure keeps a product that has
        // subscriptions, and answers 412 to some policy deletions. An existing service stays, so its children are deleted.
        void Add(string id, string type, Dictionary<string, object?> props, IReadOnlyCollection<string>? dependsOn = null)
        {
            var def = new Dictionary<string, object?> { ["type"] = type, ["properties"] = props };
            var options = new Dictionary<string, object?>();
            if (dependsOn is { Count: > 0 }) options["dependsOn"] = dependsOn.Select(d => (object?)$"${{{d}}}").ToList();
            if (ExistingServiceName is null) options["deletedWith"] = $"${{{Id}}}";
            if (options.Count > 0) def["options"] = options;
            program.AddInfraResource(id, type, def);
        }
        void Policy(string id, string type, Dictionary<string, object?> props, string? xml, string? dependsOn = null)
        {
            if (xml is null) return;
            props["format"] = "xml";
            props["value"] = xml;
            var references = References(xml);
            if (dependsOn is not null) references.Insert(0, dependsOn);
            Add(id, type, props, references);
        }
        // A policy names backends and named values only by id or display name, so Pulumi has to be told to create them first.
        List<string> References(string xml) =>
            [.. NamedValues.Where(nv => xml.Contains("{{" + nv.DisplayName + "}}", StringComparison.OrdinalIgnoreCase)).Select(nv => Child(Id + "Nv", nv.Name))];

        var servicePolicy = BuildPolicy(PolicyXml, InboundStatements, serviceScope: true);
        // Every tier but Consumption makes a service with a policy already, which azure-native won't create over. An ARM
        // deployment writes it. Consumption and existing services keep the Policy resource, so that stacks that have one don't
        // delete the policy they are replacing it with.
        if (servicePolicy is not null && ExistingServiceName is null && Options!.Sku != AzureApiManagementSku.Consumption)
        {
            // A stack of an earlier version can have the Policy resource; deleting it would remove what is written here.
            program.Supersede("azure-native:apimanagement:Policy", $"{Id}Policy");
            Add($"{Id}Policy", "azure-native:resources:Deployment", new()
            {
                ["resourceGroupName"] = rg,
                ["properties"] = ServicePolicyDeployment(service, servicePolicy),
            }, References(servicePolicy));
        }
        else
        {
            Policy($"{Id}Policy", "azure-native:apimanagement:Policy", Props(new() { ["policyId"] = "policy" }), servicePolicy);
        }

        // Secret text goes to encrypted stack config, never into Pulumi.yaml. A parameter's value is data; a literal can hold
        // Pulumi expressions, which stay in the program (config values are not interpolated) with the result marked secret.
        object NamedValueContent(AzureApiManagementNamedValueResource nv)
        {
            var configName = Child(Id + "Nv", nv.Name);
            if (nv.Parameter is { } parameter)
                return parameterValues![parameter] is { Length: > 0 } secret ? program.AddSecretValue(configName, secret) : "";
            if (!nv.Secret || nv.Value.Length == 0) return nv.Value;

            var content = new StringBuilder();
            var text = new StringBuilder();
            var hasExpression = false;
            void MoveTextToConfig()
            {
                if (text.Length > 0) content.Append(program.AddSecretValue(configName, text.ToString()));
                text.Clear();
            }

            // As Pulumi YAML reads a string, left to right: '$$' is a literal '$', and only a ["quoted key"] can hold '}'.
            var parts = Regex.Split(nv.Value, @"(\$\$|\$\{(?:\[""(?:\\""|[^""\\]|\\(?!""))*""\]|\[(?!"")|[^}\[])*\})"); // separators at odd indexes
            for (var i = 0; i < parts.Length; i++)
            {
                if (i % 2 == 0) text.Append(parts[i]);
                else if (parts[i] == "$$") text.Append('$');
                else
                {
                    MoveTextToConfig();
                    content.Append(parts[i]);
                    hasExpression = true;
                }
            }
            MoveTextToConfig();
            return hasExpression ? new Dictionary<string, object?> { ["fn::secret"] = content.ToString() } : content.ToString();
        }

        foreach (var nv in NamedValues)
        {
            using var _ = program.BeginResource(nv);
            Add(Child(Id + "Nv", nv.Name), "azure-native:apimanagement:NamedValue", Props(new()
            {
                ["namedValueId"] = nv.NamedValueName,
                ["displayName"] = nv.DisplayName,
                ["value"] = NamedValueContent(nv),
                ["secret"] = nv.Secret,
            }));
        }

        foreach (var backend in Backends)
        {
            using var _ = program.BeginResource(backend);
            Add(Child(Id + "Backend", backend.Name), "azure-native:apimanagement:Backend", Props(new()
            {
                ["backendId"] = backend.BackendName,
                ["url"] = ResolveBackendUrl(backend, _generating),
                ["protocol"] = backend.Protocol,
                ["tls"] = new Dictionary<string, object?>
                {
                    ["validateCertificateChain"] = backend.ValidateCertificateChain,
                    ["validateCertificateName"] = backend.ValidateCertificateChain,
                },
            }));
        }

        foreach (var api in Apis)
        {
            using var _ = program.BeginResource(api);
            var apiId = Child(Id + "Api", api.Name);
            var apiRef = $"${{{apiId}.name}}";
            Add(apiId, "azure-native:apimanagement:Api", Props(ApiProperties(api)));

            var inbound = new List<string>(api.InboundStatements);
            if (api.Backend is { } b) inbound.Insert(0, $"<set-backend-service backend-id=\"{System.Security.SecurityElement.Escape(b.BackendName)}\" />");
            Policy($"{apiId}Policy", "azure-native:apimanagement:ApiPolicy", Props(new() { ["apiId"] = apiRef, ["policyId"] = "policy" }),
                BuildPolicy(api.PolicyXml, inbound), api.Backend is { } routed ? Child(Id + "Backend", routed.Name) : null);

            // A routed API without modeled operations forwards every method and path (a wildcard proxy).
            var operations = EffectiveOperations(api);
            foreach (var op in operations)
            {
                var opId = Child(apiId + "Op", op.Name);
                var operation = Props(new()
                {
                    ["apiId"] = apiRef,
                    ["operationId"] = op.OperationName,
                    ["displayName"] = op.DisplayName,
                    ["method"] = op.Method,
                    ["urlTemplate"] = op.UrlTemplate,
                });
                // API Management rejects a template with parameters that aren't declared.
                var templateParameters = TemplateParameterNames(op.UrlTemplate).ToList();
                if (templateParameters.Count > 0)
                    operation["templateParameters"] = templateParameters.Select(name =>
                        (object?)new Dictionary<string, object?> { ["name"] = name, ["type"] = "string", ["required"] = true }).ToList();
                Add(opId, "azure-native:apimanagement:ApiOperation", operation);
                Policy($"{opId}Policy", "azure-native:apimanagement:ApiOperationPolicy",
                    Props(new() { ["apiId"] = apiRef, ["operationId"] = $"${{{opId}.name}}", ["policyId"] = "policy" }),
                    BuildPolicy(op.PolicyXml, op.InboundStatements));
            }
        }

        foreach (var product in Products)
        {
            using var _ = program.BeginResource(product);
            var productId = Child(Id + "Product", product.Name);
            var props = Props(new()
            {
                ["productId"] = product.ProductName,
                ["displayName"] = product.DisplayName,
                ["state"] = product.State,
                ["subscriptionRequired"] = product.SubscriptionRequired,
            });
            if (product.SubscriptionRequired)
            {
                props["approvalRequired"] = product.ApprovalRequired;
                if (product.SubscriptionsLimit is { } limit) props["subscriptionsLimit"] = limit;
            }
            Add(productId, "azure-native:apimanagement:Product", props);
            foreach (var api in product.Apis)
                Add(Child(productId + "Api", api.Name), "azure-native:apimanagement:ProductApi", Props(new()
                {
                    ["productId"] = $"${{{productId}.name}}",
                    ["apiId"] = $"${{{Child(Id + "Api", api.Name)}.name}}",
                }));
        }

        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
    }

    /// <summary>The backend URL as a literal or a Pulumi expression (<c>https://${app.configuration.ingress.fqdn}</c>) that also orders the backend after the app.</summary>
    internal string ResolveBackendUrl(AzureApiManagementBackendResource backend, PulumiStackResource? generating)
    {
        if (backend.UrlOverride is { } urlOverride) return urlOverride;
        if (backend.Compute is { } compute)
        {
            var env = compute.GetComputeEnvironment()
                ?? compute.Annotations.OfType<DeploymentTargetAnnotation>().Select(a => a.ComputeEnvironment).FirstOrDefault()
                ?? throw new InvalidOperationException(
                    $"Backend '{backend.Name}': resource '{compute.Name}' has no compute environment. Call WithComputeEnvironment(...) with an Azure Container Apps environment.");
            if (env is not AzureContainerAppEnvironmentResource aca)
                throw new NotSupportedException(
                    $"Backend '{backend.Name}': compute environment '{env.Name}' ({env.GetType().Name}) is not supported; use an Azure Container Apps environment, or pass a URL / PulumiOutputReference.");
            if (compute.Annotations.OfType<PulumiContainerAppJobAnnotation>().Any())
                throw new InvalidOperationException($"Backend '{backend.Name}': '{compute.Name}' is deployed as a Container Apps job, which has no ingress.");
            var apimStack = generating ?? Stack;
            var envStack = aca.Stack;
            if (envStack is not null && apimStack is not null && envStack != apimStack)
                throw new InvalidOperationException(
                    $"Backend '{backend.Name}': '{compute.Name}' is hosted in Pulumi stack '{envStack.Name}' but API Management '{Name}' is in '{apimStack.Name}'. They must share a stack for the ingress FQDN to be referenced directly.");
            if (!compute.GetEndpoints().Any(e => e.EndpointAnnotation.UriScheme is "http" or "https" && e.EndpointAnnotation.IsExternal))
                throw new InvalidOperationException(
                    $"Backend '{backend.Name}': resource '{compute.Name}' has no external http or https endpoint (an internal-only ingress is not reachable from API Management). Call WithExternalHttpEndpoints() on it.");
            return $"https://${{{AzureContainerAppEnvironmentResource.AppId(compute.Name)}.configuration.ingress.fqdn}}";
        }
        return backend.Url!;
    }
}
