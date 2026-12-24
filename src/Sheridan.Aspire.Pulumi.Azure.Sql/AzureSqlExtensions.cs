using Sheridan.Aspire.Pulumi.Azure.Base;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Azure.Storage;

namespace Aspire.Hosting;

/// <summary>Pulumi counterparts of the extension methods in the official <c>Aspire.Hosting.Azure.Sql</c> package.</summary>
public static class AzureSqlExtensions
{
    /// <summary>Adds an Azure SQL server that the Pulumi stack provisions. Mirrors <c>AddAzureSqlServer</c>.</summary>
    public static IResourceBuilder<AzureSqlServerResource> AddPulumiAzureSqlServer(this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        var server = new AzureSqlServerResource(name);
        var resource = builder.AddPulumiAzureResource(server, resourceGroup).ExcludeFromManifest();
        // Once the app model is complete: a private endpoint for the server changes what its role scripts need.
        if (builder.ExecutionContext.IsPublishMode)
            builder.Eventing.Subscribe<BeforeStartEvent>((e, _) =>
            {
                SqlPrivateScriptNetwork.Prepare(builder, e.Model, server);
                return Task.CompletedTask;
            });
        return resource;
    }

    /// <summary>Alias of <see cref="AddPulumiAzureSqlServer"/> following the <c>AddPulumiSql</c> naming of the issue.</summary>
    public static IResourceBuilder<AzureSqlServerResource> AddPulumiSql(this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup) =>
        builder.AddPulumiAzureSqlServer(name, resourceGroup);

    /// <summary>Adds a database to the server. <paramref name="databaseName"/> defaults to <paramref name="name"/>. Mirrors <c>AddDatabase</c>.</summary>
    public static IResourceBuilder<AzureSqlDatabaseResource> AddDatabase(
        this IResourceBuilder<AzureSqlServerResource> builder, string name, string? databaseName = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (builder.Resource.Databases.Any(d => d.Name == name))
            throw new ArgumentException($"A database named '{name}' was already added to '{builder.Resource.Name}'.", nameof(name));
        var resource = new AzureSqlDatabaseResource(name, databaseName ?? name, builder.Resource);
        builder.Resource.Databases.Add(resource);
        return builder.ApplicationBuilder.AddResource(resource).WithParentRelationship(builder).ExcludeFromManifest();
    }

    /// <summary>
    /// Uses an existing server instead of creating one (no server, admin identity or role scripts are provisioned;
    /// firewall rules and databases are still applied to it). Mirrors <c>PublishAsExisting</c>.
    /// </summary>
    /// <remarks>A null <paramref name="resourceGroupName"/> means the group given when the resource was added.</remarks>
    public static IResourceBuilder<AzureSqlServerResource> PublishAsExisting(
        this IResourceBuilder<AzureSqlServerResource> builder, string existingResourceName, string? resourceGroupName)
    {
        ArgumentException.ThrowIfNullOrEmpty(existingResourceName);
        if (resourceGroupName is not null) ArgumentException.ThrowIfNullOrEmpty(resourceGroupName);
        builder.Resource.ExistingServerName = existingResourceName;
        if (resourceGroupName is not null) builder.Resource.UseResourceGroupOfExisting(resourceGroupName);
        return builder;
    }

    /// <summary>Alias of <see cref="PublishAsExisting"/> (this resource has no local run mode). Mirrors <c>AsExisting</c>.</summary>
    public static IResourceBuilder<AzureSqlServerResource> AsExisting(
        this IResourceBuilder<AzureSqlServerResource> builder, string existingResourceName, string? resourceGroupName) =>
        builder.PublishAsExisting(existingResourceName, resourceGroupName);

    /// <summary>Adds a server firewall rule (in addition to the default AllowAllAzureIps). Pulumi-specific convenience.</summary>
    public static IResourceBuilder<AzureSqlServerResource> WithFirewallRule(
        this IResourceBuilder<AzureSqlServerResource> builder, string name, string startIpAddress, string endIpAddress)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(startIpAddress);
        ArgumentException.ThrowIfNullOrEmpty(endIpAddress);
        builder.Resource.FirewallRules.Add((name, startIpAddress, endIpAddress));
        return builder;
    }

    /// <summary>
    /// The subnet the database role scripts run in when the server has a private endpoint. It is delegated to Azure Container
    /// Instances, so it can't also hold private endpoints. Without it, one is added to the endpoint's virtual network.
    /// Mirrors <c>WithAdminDeploymentScriptSubnet</c>.
    /// </summary>
    public static IResourceBuilder<AzureSqlServerResource> WithAdminDeploymentScriptSubnet(
        this IResourceBuilder<AzureSqlServerResource> builder, IResourceBuilder<PulumiSubnetResource> subnet)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(subnet);
        builder.Resource.ScriptSubnet = subnet.Resource;
        return builder;
    }

    /// <summary>
    /// The storage account the database role scripts use when the server has a private endpoint. Without it, one is added.
    /// Shared key access is turned on for it (the script service mounts a file share) and it gets a private endpoint for
    /// files, which turns its public network access off. Mirrors <c>WithAdminDeploymentScriptStorage</c>.
    /// </summary>
    public static IResourceBuilder<AzureSqlServerResource> WithAdminDeploymentScriptStorage(
        this IResourceBuilder<AzureSqlServerResource> builder, IResourceBuilder<AzureStorageResource> storage)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(storage);
        builder.Resource.ScriptStorage = storage.Resource;
        return builder;
    }

    /// <summary>Adds an elastic pool (default SKU GP_Gen5_2) that databases can join with <see cref="WithElasticPool"/>.</summary>
    public static IResourceBuilder<AzureSqlElasticPoolResource> AddElasticPool(
        this IResourceBuilder<AzureSqlServerResource> builder, string name, string? poolName = null, string sku = "GP_Gen5_2")
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        var resource = new AzureSqlElasticPoolResource(name, poolName ?? name, sku, builder.Resource);
        builder.Resource.ElasticPools.Add(resource);
        return builder.ApplicationBuilder.AddResource(resource).WithParentRelationship(builder).ExcludeFromManifest();
    }

    /// <summary>Places the database in an elastic pool of the same server instead of the free-tier serverless SKU.</summary>
    public static IResourceBuilder<AzureSqlDatabaseResource> WithElasticPool(
        this IResourceBuilder<AzureSqlDatabaseResource> builder, IResourceBuilder<AzureSqlElasticPoolResource> pool)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(pool);
        if (pool.Resource.Parent != builder.Resource.Parent)
            throw new ArgumentException("The elastic pool must belong to the same server as the database.", nameof(pool));
        builder.Resource.ElasticPool = pool.Resource;
        return builder;
    }
}
