using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Sheridan.Aspire.Pulumi.Azure.ConnectorNamespace;

/// <summary>
/// An Azure Connector Namespace provisioned by Pulumi, mirroring Aspire.Hosting.Azure.ConnectorNamespace's Bicep:
/// a <c>Microsoft.Web/connectorGateways</c> (system-assigned identity) with connections, connection access policies,
/// MCP server configurations and their access policies.
/// <para>
/// The azure-native provider has no <c>connectorGateways</c> resource (it is a preview ARM contract without published
/// metadata), so each of these is an <c>azure-native:resources:Resource</c> with the resource types and
/// <c>2026-05-01-preview</c> API version of the official Bicep. Pulumi then deletes what it created, and only that: an ARM
/// deployment would keep its resources when it is deleted or a resource is taken out of its template.
/// </para>
/// </summary>
public sealed class AzureConnectorNamespaceResource(string name) : PulumiAzureResource(name), IPulumiExistingResource
{
    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingGatewayName = name;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    internal const string ApiVersion = "2026-05-01-preview";
    private const string GatewayType = "Microsoft.Web/connectorGateways";
    private const string ResourceToken = "azure-native:resources:Resource";

    /// <summary>Name of an existing gateway (set by PublishAsExisting/AsExisting); when set the gateway itself is not created.</summary>
    public string? ExistingGatewayName { get; internal set; }

    internal List<AzureConnectorNamespaceConnectionResource> Connections { get; } = [];
    internal List<AzureConnectorNamespaceMcpServerConfigResource> McpServerConfigs { get; } = [];
    /// <summary>Program ids of the connections, configurations and access policies, filled while the program is generated.</summary>
    internal List<string> ChildIds { get; } = [];

    internal PulumiOutputReference OutputRef(string suffix) =>
        Output(suffix);

    /// <summary>The generated gateway name (composed from the app, resource and stack names; see docs/naming.md).</summary>
    public PulumiOutputReference NameOutputReference => OutputRef("Name");
    public PulumiOutputReference IdOutputReference => OutputRef("Id");
    /// <summary>Principal id of the gateway's system-assigned identity.</summary>
    public PulumiOutputReference PrincipalId => OutputRef("PrincipalId");
    public PulumiOutputReference TenantId => OutputRef("TenantId");

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string rg, string location)
    {
        var existing = ExistingGatewayName;
        if (existing is not null) RequireExistingResourceGroup("connector gateway");
        var gatewayName = existing ?? NameFor(AzureNameKind.ConnectorGateway);
        var gatewayPath = $"connectorGateways/{gatewayName}";
        ChildIds.Clear();

        // Adds a generic resource. 'parentPath' is what lies between "Microsoft.Web/" and the type: empty for the gateway.
        void Add(string id, string parentPath, string type, string resourceName, List<string> dependsOn, Dictionary<string, object?> body)
        {
            if (program.Resources.ContainsKey(id))
                throw new InvalidOperationException($"'{Name}' needs the Pulumi resource id '{id}', which the program already has. Rename the connection, MCP server configuration or access policy.");
            var properties = new Dictionary<string, object?>
            {
                ["resourceGroupName"] = rg,
                ["resourceProviderNamespace"] = "Microsoft.Web",
                ["parentResourcePath"] = parentPath,
                ["resourceType"] = type,
                ["resourceName"] = resourceName,
                ["apiVersion"] = ApiVersion,
            };
            foreach (var (key, value) in body) properties[key] = value;
            var definition = new Dictionary<string, object?> { ["type"] = ResourceToken, ["properties"] = properties };
            if (dependsOn.Count > 0)
                definition["options"] = new Dictionary<string, object?> { ["dependsOn"] = dependsOn.Select(d => (object?)$"${{{d}}}").ToList() };
            program.AddInfraResource(id, ResourceToken, definition);
            if (id != Id) ChildIds.Add(id);
        }

        // An existing gateway is not in the program, so children have nothing to depend on.
        List<string> GatewayDependsOn() => existing is null ? [Id] : [];
        static string ChildId(string parent, string kind, string childName) => PulumiAzureProgramExtensions.ToPulumiId($"{parent}-{kind}-{childName}");

        // An access policy has a location: that of the gateway.
        var gatewayLocation = location;
        if (existing is null)
        {
            Add(Id, "", "connectorGateways", gatewayName, [], new()
            {
                ["location"] = location,
                ["identity"] = new Dictionary<string, object?> { ["type"] = "SystemAssigned" },
                ["properties"] = new Dictionary<string, object?>(),
                ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = Name },
            });
        }
        else
        {
            AddExistingGatewayLookup(program, rg, existing);
            gatewayLocation = $"${{{Id}.properties.outputs.location.value}}";
        }

        var connectionIds = new Dictionary<AzureConnectorNamespaceConnectionResource, string>();
        foreach (var connection in Connections.Where(c => !c.IsExisting))
        {
            var connectionId = connectionIds[connection] = ChildId(Id, "Connection", connection.ConnectionName);
            Add(connectionId, gatewayPath, "connections", connection.ConnectionName, GatewayDependsOn(), new()
            {
                ["properties"] = new Dictionary<string, object?>
                {
                    ["displayName"] = connection.DisplayName ?? connection.ConnectionName,
                    ["connectorName"] = connection.ConnectorName,
                },
            });

            foreach (var policy in connection.AccessPolicies)
            {
                var objectId = policy.Identity is { } identity ? $"${{{identity.Id}.principalId}}" : policy.ObjectId;
                var tenantId = policy.Identity is { } owner ? $"${{{owner.Id}.tenantId}}" : policy.TenantId;
                Add(ChildId(connectionId, "Access", policy.PolicyName),
                    $"{gatewayPath}/connections/{connection.ConnectionName}", "accessPolicies", policy.PolicyName, [connectionId], new()
                    {
                        ["location"] = gatewayLocation,
                        ["properties"] = Principal(objectId, tenantId),
                    });
            }
        }

        foreach (var config in McpServerConfigs)
        {
            if (!config.IsExisting && config.Connectors.Count == 0)
                throw new InvalidOperationException($"MCP server configuration '{config.Name}' requires a connector. Call WithConnector before generating the Azure deployment.");
            if (!config.IsExisting && config.AccessPolicies.Count == 0)
                throw new InvalidOperationException($"MCP server configuration '{config.Name}' requires an access policy. Call WithAccessPolicy before generating the Azure deployment.");
            if (config.IsExisting) continue;

            var connectors = new List<object?>();
            var dependsOn = GatewayDependsOn();
            foreach (var connector in config.Connectors)
            {
                if (connectionIds.TryGetValue(connector.Connection, out var connectionId))
                    dependsOn.Add(connectionId);
                var connectorNode = new Dictionary<string, object?>
                {
                    ["name"] = connector.Name,
                    ["connectionName"] = connector.Connection.ConnectionName,
                    ["displayName"] = connector.DisplayName ?? connector.Name,
                };
                if (!string.IsNullOrWhiteSpace(connector.Description)) connectorNode["description"] = connector.Description;
                connectorNode["operations"] = connector.Operations.Select(o =>
                {
                    // The gateway refuses an operation without a description.
                    var display = o.DisplayName ?? o.Name;
                    return (object?)new Dictionary<string, object?>
                    {
                        ["name"] = o.Name,
                        ["displayName"] = display,
                        ["description"] = string.IsNullOrWhiteSpace(o.Description) ? display : o.Description,
                    };
                }).ToList();
                connectors.Add(connectorNode);
            }

            var configProps = new Dictionary<string, object?>();
            if (!string.IsNullOrWhiteSpace(config.Description)) configProps["description"] = config.Description;
            configProps["state"] = "Enabled";
            configProps["connectors"] = connectors;
            var configId = ChildId(Id, "Mcp", config.ConfigName);
            Add(configId, gatewayPath, "mcpserverConfigs", config.ConfigName, dependsOn, new()
            {
                ["kind"] = "ManagedMcpServer",
                ["properties"] = configProps,
            });

            foreach (var policy in config.AccessPolicies)
            {
                var props = Principal(policy.ObjectId, policy.TenantId);
                props["principalType"] = policy.PrincipalType.ToString();
                // The service requires the access-policy name to match the principal object id.
                Add(ChildId(configId, "Access", policy.ObjectId),
                    $"{gatewayPath}/mcpserverConfigs/{config.ConfigName}", "accessPolicies", policy.ObjectId, [configId], new()
                    {
                        ["location"] = gatewayLocation,
                        ["properties"] = props,
                    });
            }
        }

        if (existing is null)
        {
            program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";
            program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
            program.Outputs[$"{Id}PrincipalId"] = $"${{{Id}.identity.principalId}}";
            program.Outputs[$"{Id}TenantId"] = $"${{{Id}.identity.tenantId}}";
        }
        else
            foreach (var (suffix, output) in new[] { ("Id", "id"), ("Name", "name"), ("PrincipalId", "principalId"), ("TenantId", "tenantId") })
                program.Outputs[$"{Id}{suffix}"] = $"${{{Id}.properties.outputs.{output}.value}}";

        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Reads an existing gateway with a deployment that has no resources, only outputs. The gateway may have no system-assigned
    /// identity, and reading a missing property fails.
    /// </summary>
    private void AddExistingGatewayLookup(PulumiProgram program, string rg, string gatewayName)
    {
        const string gw = "variables('gatewayName')";
        var gateway = $"reference(resourceId('{GatewayType}', {gw}), '{ApiVersion}', 'Full')";
        string IdentityProperty(string property) => $"coalesce(tryGet(tryGet({gateway}, 'identity'), '{property}'), '')";
        program.AddInfraResource(Id, "azure-native:resources:Deployment", new Dictionary<string, object?>
        {
            ["type"] = "azure-native:resources:Deployment",
            ["properties"] = new Dictionary<string, object?>
            {
                ["resourceGroupName"] = rg,
                ["deploymentName"] = $"{Name}-connector-namespace",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["mode"] = "Incremental",
                    ["template"] = new Dictionary<string, object?>
                    {
                        ["$schema"] = "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                        ["contentVersion"] = "1.0.0.0",
                        ["variables"] = new Dictionary<string, object?> { ["gatewayName"] = gatewayName },
                        ["resources"] = new List<object?>(),
                        ["outputs"] = new Dictionary<string, object?>
                        {
                            ["id"] = Out($"resourceId('{GatewayType}', {gw})"),
                            ["name"] = Out(gw),
                            ["location"] = Out($"{gateway}.location"),
                            ["principalId"] = Out(IdentityProperty("principalId")),
                            ["tenantId"] = Out(IdentityProperty("tenantId")),
                        },
                    },
                },
                ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = Name },
            },
        });
    }

    private static Dictionary<string, object?> Principal(string? objectId, string? tenantId) => new()
    {
        ["principal"] = new Dictionary<string, object?>
        {
            ["type"] = "ActiveDirectory",
            ["identity"] = new Dictionary<string, object?> { ["objectId"] = objectId, ["tenantId"] = tenantId },
        },
    };

    private static Dictionary<string, object?> Out(string expression) =>
        new() { ["type"] = "string", ["value"] = $"[{expression}]" };
}
