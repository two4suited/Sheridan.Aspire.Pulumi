using Sheridan.Aspire.Pulumi.Provisioning;

namespace Sheridan.Aspire.Pulumi.Azure.ConnectorNamespace;

/// <summary>
/// Infrastructure handed to <c>ConfigureInfrastructure</c> on a Pulumi Connector Namespace. Because azure-native has no
/// <c>connectorGateways</c> resource, the gateway and its children are <c>azure-native:resources:Resource</c> entries: <c>Set</c> takes
/// its inputs, with the ARM properties under <c>properties.</c> (e.g. <c>Gateway.Set("tags.team", "mail")</c>).
/// </summary>
public sealed class PulumiConnectorNamespaceInfrastructure(PulumiInfrastructure inner, AzureConnectorNamespaceResource owner) : PulumiInfrastructure(inner.Program)
{
    /// <summary>The gateway (<c>Microsoft.Web/connectorGateways</c>) resource. Throws for gateways declared with PublishAsExisting.</summary>
    public PulumiResourceNode Gateway => owner.ExistingGatewayName is null
        ? GetResource(owner.Id)
        : throw new InvalidOperationException($"'{owner.Name}' uses an existing gateway; the program does not create a gateway resource.");

    /// <summary>The connections, MCP server configurations and access policies that the stack creates.</summary>
    public IEnumerable<PulumiResourceNode> Children => Present(owner.ChildIds);
}
