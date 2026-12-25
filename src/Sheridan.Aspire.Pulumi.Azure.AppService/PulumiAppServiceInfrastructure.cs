using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Provisioning;

namespace Sheridan.Aspire.Pulumi.Azure.AppService;

/// <summary>
/// Infrastructure handed to <c>ConfigureInfrastructure</c> on a Pulumi App Service environment. Port of the Azure.Provisioning
/// AppService overlay. Upstream has no no-argument lookup root: plans and sites are reached by identifier lookup, as here.
/// Properties use azure-native names, e.g. <c>GetWebApp("api").Set("siteConfig.alwaysOn", true)</c>.
/// </summary>
public sealed class PulumiAppServiceInfrastructure(PulumiInfrastructure inner, AzureAppServiceEnvironmentResource owner) : PulumiInfrastructure(inner.Program)
{
    /// <summary>The <c>azure-native:web:AppServicePlan</c> shared by the environment's sites.</summary>
    public PulumiResourceNode GetAppServicePlan() => GetResource(owner.PlanResourceId);

    /// <summary>The <c>azure-native:web:WebApp</c> emitted for the compute resource with the given Aspire name.</summary>
    public PulumiResourceNode GetWebApp(string computeResourceName) => GetResource(AzureAppServiceEnvironmentResource.AppId(computeResourceName));

    /// <summary>
    /// The <c>azure-native:web:WebAppSiteContainer</c> that runs the image of the web app of the compute resource with the given
    /// Aspire name. Only apps with the dashboard's telemetry sidecar have one; it throws for the others. The site is switched to it
    /// after the callbacks, and takes over what they set on the site: <c>linuxFxVersion</c>, <c>appCommandLine</c>, the
    /// <c>WEBSITES_PORT</c> setting and the registry identity. What a callback sets on the container itself wins.
    /// </summary>
    public PulumiResourceNode GetSiteContainer(string computeResourceName) => GetResource(AzureAppServiceEnvironmentResource.MainContainerId(computeResourceName));
}

public static class PulumiAppServiceInfrastructureExtensions
{
    /// <summary>Pulumi equivalent of the overlay's <c>ConfigureInfrastructure</c>: customize the App Service resources before the program is emitted.</summary>
    public static IResourceBuilder<AzureAppServiceEnvironmentResource> ConfigureInfrastructure(
        this IResourceBuilder<AzureAppServiceEnvironmentResource> builder, Action<PulumiAppServiceInfrastructure> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var owner = builder.Resource;
        return PulumiInfrastructureExtensions.ConfigureInfrastructure(builder, infra => configure(new PulumiAppServiceInfrastructure(infra, owner)));
    }
}
