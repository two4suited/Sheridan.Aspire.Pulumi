using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Provisioning;

namespace Sheridan.Aspire.Pulumi.Azure.PostgreSQL;

/// <summary>
/// Infrastructure handed to <c>ConfigureInfrastructure</c> on a Pulumi PostgreSQL flexible server. Port of the Azure.Provisioning
/// PostgreSql overlay (root: <c>PostgreSqlFlexibleServer</c>). Properties use azure-native names, e.g.
/// <c>PostgreSqlFlexibleServer.Set("sku.name", "Standard_D2s_v3")</c>.
/// </summary>
public sealed class PulumiPostgresInfrastructure(PulumiInfrastructure inner, AzurePostgresFlexibleServerResource owner) : PulumiInfrastructure(inner.Program)
{
    /// <summary>The <c>azure-native:dbforpostgresql:Server</c>.</summary>
    public PulumiResourceNode PostgreSqlFlexibleServer => owner.ExistingServerName is null
        ? GetResource(owner.Id)
        : throw new InvalidOperationException($"'{owner.Name}' is an existing flexible server; there is no resource to configure.");

    /// <summary>The firewall rules (<c>azure-native:dbforpostgresql:FirewallRule</c>) of this server.</summary>
    public IEnumerable<PulumiResourceNode> FirewallRules =>
        Present([$"{owner.Id}FirewallRuleAllowAllAzureIps"]);

    /// <summary>The databases (<c>azure-native:dbforpostgresql:Database</c>) of this server.</summary>
    public IEnumerable<PulumiResourceNode> Databases =>
        Present(owner.Databases.Select(d => $"{owner.Id}{d.Id}"));
}

public static class PulumiPostgresInfrastructureExtensions
{
    /// <summary>Pulumi equivalent of the overlay's <c>ConfigureInfrastructure</c>: customize the PostgreSQL resources before the program is emitted.</summary>
    public static IResourceBuilder<AzurePostgresFlexibleServerResource> ConfigureInfrastructure(
        this IResourceBuilder<AzurePostgresFlexibleServerResource> builder, Action<PulumiPostgresInfrastructure> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var owner = builder.Resource;
        return PulumiInfrastructureExtensions.ConfigureInfrastructure(builder, infra => configure(new PulumiPostgresInfrastructure(infra, owner)));
    }
}
