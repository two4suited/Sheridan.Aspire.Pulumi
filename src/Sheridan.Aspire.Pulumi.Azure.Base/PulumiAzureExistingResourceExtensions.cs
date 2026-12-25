using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Aspire.Hosting;

/// <summary>
/// <c>AsExisting</c>, <c>PublishAsExisting</c> and <c>RunAsExisting</c> for the Pulumi Azure resources, mirroring the official
/// <c>ExistingAzureResourceExtensions</c>. An existing resource is looked up, never changed or deleted; child resources and role
/// assignments are still applied to it. See each package's README for what is skipped.
/// </summary>
public static class PulumiAzureExistingResourceExtensions
{
    /// <summary>Uses an existing resource when publishing, instead of creating one.</summary>
    /// <param name="builder">The resource.</param>
    /// <param name="existingResourceName">Name of the existing resource.</param>
    /// <param name="resourceGroupName">Its resource group; when omitted, the group given when the resource was added, which must then be existing too.</param>
    public static IResourceBuilder<T> PublishAsExisting<T>(
        this IResourceBuilder<T> builder, string existingResourceName, string? resourceGroupName = null)
        where T : IResource, IPulumiExistingResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(existingResourceName);
        if (resourceGroupName is not null) ArgumentException.ThrowIfNullOrEmpty(resourceGroupName);
        builder.Resource.ResetExisting();
        builder.Resource.SetExisting(existingResourceName, resourceGroupName);
        return builder;
    }

    /// <summary>
    /// Like <see cref="PublishAsExisting{T}(IResourceBuilder{T}, string, string?)"/> with parameters, so each environment can name
    /// its own resource. The program reads them from the stack config entries named after the parameters; a parameter's value is
    /// the default of its entry, and one without a value has to be set on the stack or in its ESC environment.
    /// </summary>
    public static IResourceBuilder<T> PublishAsExisting<T>(
        this IResourceBuilder<T> builder, IResourceBuilder<ParameterResource> nameParameter,
        IResourceBuilder<ParameterResource>? resourceGroupParameter = null)
        where T : IResource, IPulumiExistingResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(nameParameter);
        builder.Resource.ResetExisting();
        builder.Resource.SetExisting(
            builder.Resource.UseExistingParameter(nameParameter.Resource),
            resourceGroupParameter is null ? null : builder.Resource.UseExistingParameter(resourceGroupParameter.Resource));
        return builder;
    }

    /// <summary>
    /// Alias of <see cref="PublishAsExisting{T}(IResourceBuilder{T}, string, string?)"/>. It does not change <c>aspire run</c>: add
    /// <c>RunAsExisting</c>, or the resource's emulator or container, for local runs.
    /// </summary>
    public static IResourceBuilder<T> AsExisting<T>(
        this IResourceBuilder<T> builder, string existingResourceName, string? resourceGroupName = null)
        where T : IResource, IPulumiExistingResource =>
        builder.PublishAsExisting(existingResourceName, resourceGroupName);

    /// <summary>Alias of <see cref="PublishAsExisting{T}(IResourceBuilder{T}, IResourceBuilder{ParameterResource}, IResourceBuilder{ParameterResource}?)"/>.</summary>
    public static IResourceBuilder<T> AsExisting<T>(
        this IResourceBuilder<T> builder, IResourceBuilder<ParameterResource> nameParameter,
        IResourceBuilder<ParameterResource>? resourceGroupParameter = null)
        where T : IResource, IPulumiExistingResource =>
        builder.PublishAsExisting(nameParameter, resourceGroupParameter);

    /// <summary>
    /// In run mode, uses the deployed resource <paramref name="existingResourceName"/>: the connection string is built from the name,
    /// so no generated Pulumi project or stack output is needed. Clients sign in with the developer's Azure credentials, which
    /// need their own roles on the resource. No effect in publish mode. Mirrors <c>RunAsExisting</c>.
    /// </summary>
    /// <param name="builder">The resource.</param>
    /// <param name="existingResourceName">Name of the resource, or its host name or URL (needed outside the Azure public cloud).</param>
    /// <param name="resourceGroupName">Accepted for parity with the official <c>RunAsExisting</c>; not used, as the name alone addresses the resource.</param>
    public static IResourceBuilder<T> RunAsExisting<T>(
        this IResourceBuilder<T> builder, string existingResourceName, string? resourceGroupName = null)
        where T : IResource, IPulumiRunAsExistingResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(existingResourceName);
        var host = (existingResourceName.Contains("://", StringComparison.Ordinal)
            ? new Uri(existingResourceName).Host
            : existingResourceName.TrimEnd('/'));
        if (!host.Contains('.')) host = $"{host}.{builder.Resource.RunAsExistingDomain}";
        return builder.RunAsExistingCore(ReferenceExpression.Create($"{host}"));
    }

    /// <summary>
    /// Like <see cref="RunAsExisting{T}(IResourceBuilder{T}, string, string?)"/> with the resource's name (not its host name, and only
    /// in the Azure public cloud) supplied by a parameter.
    /// </summary>
    public static IResourceBuilder<T> RunAsExisting<T>(
        this IResourceBuilder<T> builder, IResourceBuilder<ParameterResource> nameParameter,
        IResourceBuilder<ParameterResource>? resourceGroupParameter = null)
        where T : IResource, IPulumiRunAsExistingResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(nameParameter);
        var domain = builder.Resource.RunAsExistingDomain;
        return builder.RunAsExistingCore(ReferenceExpression.Create($"{nameParameter.Resource}.{domain}"));
    }

    private static IResourceBuilder<T> RunAsExistingCore<T>(this IResourceBuilder<T> builder, ReferenceExpression host)
        where T : IResource, IPulumiRunAsExistingResource
    {
        if (builder.ApplicationBuilder.ExecutionContext.IsPublishMode) return builder;
        var resource = builder.Resource;
        if (resource.RunAsExistingConflict is { } conflict)
            throw new InvalidOperationException($"'{resource.Name}' can't use RunAsExisting: {conflict}");
        if (resource.RunAsExistingHost is not null)
            throw new InvalidOperationException($"'{resource.Name}' is already configured with RunAsExisting.");
        resource.RunAsExistingHost = host;
        RunAsExistingInitializer.Register(builder.ApplicationBuilder, resource);
        return builder;
    }
}
