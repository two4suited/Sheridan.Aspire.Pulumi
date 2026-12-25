using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Sql;

namespace Aspire.Hosting;

/// <summary>Local run and SKU options of a Pulumi Azure SQL server, mirroring <c>Aspire.Hosting.Azure.Sql</c>.</summary>
public static class AzureSqlLocalRunExtensions
{
    /// <summary>
    /// Runs a local SQL Server container instead of connecting to the Pulumi-provisioned server; its databases are created in the
    /// container. No effect in publish mode. Mirrors <c>RunAsContainer</c>.
    /// </summary>
    public static IResourceBuilder<AzureSqlServerResource> RunAsContainer(
        this IResourceBuilder<AzureSqlServerResource> builder,
        Action<IResourceBuilder<SqlServerServerResource>>? configureContainer = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.ApplicationBuilder.ExecutionContext.IsPublishMode) return builder;
        if (builder.Resource.RunAsExistingHost is not null)
            throw new InvalidOperationException($"'{builder.Resource.Name}' is already configured with RunAsExisting.");
        if (builder.Resource.InnerResource is not null)
            throw new InvalidOperationException($"'{builder.Resource.Name}' already runs as a container.");

        var container = builder.ApplicationBuilder.AddSqlServer($"{builder.Resource.Name}-container")
            .WithParentRelationship(builder)
            .ExcludeFromManifest();
        builder.Resource.InnerResource = container.Resource;
        LocalContainerState.Follow(builder.ApplicationBuilder, builder.Resource, container.Resource);

        foreach (var db in builder.Resource.Databases)
            RunInContainer(builder.ApplicationBuilder, db, container);

        configureContainer?.Invoke(container);
        return builder;
    }

    /// <summary>
    /// Lets Azure choose the database's SKU instead of the free-tier serverless one. Azure's default might not use the free offer.
    /// A database in an elastic pool takes its SKU from the pool either way. Mirrors <c>WithDefaultAzureSku</c>.
    /// </summary>
    public static IResourceBuilder<AzureSqlDatabaseResource> WithDefaultAzureSku(this IResourceBuilder<AzureSqlDatabaseResource> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Resource.UseDefaultAzureSku = true;
        return builder;
    }

    internal static void RunInContainer(
        IDistributedApplicationBuilder appBuilder, AzureSqlDatabaseResource db, IResourceBuilder<SqlServerServerResource> container)
    {
        db.InnerResource = container.AddDatabase($"{db.Name}-container", db.DatabaseName).Resource;
        LocalContainerState.Follow(appBuilder, db, db.InnerResource, container.Resource);
    }
}
