using System.Collections;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Provisioning;

namespace Sheridan.Aspire.Pulumi.Azure.AppService;

/// <summary>
/// A web app in the program. The App Service environment first describes every site the classic way (<c>DOCKER|&lt;image&gt;</c>), runs the
/// <c>ConfigureInfrastructure</c> callbacks, and then has <see cref="Complete"/> move the site to site containers, which the dashboard's
/// telemetry sidecar needs. So callbacks written for a classic site keep working, and a site that only runs the classic way stays one.
/// </summary>
/// <param name="resourceName">The compute resource's Aspire name.</param>
/// <param name="targetPort">The port the container listens on, unless <c>WEBSITES_PORT</c> says otherwise.</param>
/// <param name="addedSettings">The app settings added by the environment, which give way to the app's own of the same name.</param>
internal sealed class DashboardTelemetry(string resourceName, int targetPort, IReadOnlyCollection<object?> addedSettings)
{
    private const string ContainerType = "azure-native:web:WebAppSiteContainer";
    private const string SettingsType = "azure-native:web:WebAppApplicationSettings";
    private const string SiteContainers = "SITECONTAINERS";
    private const string Docker = "DOCKER|";
    private const string OtlpEndpoint = "OTEL_EXPORTER_OTLP_ENDPOINT";
    private const string SidecarEndpoint = "http://localhost:6001";

    // The site container properties that follow from the site's.
    private Dictionary<string, object?> _derived = [];

    private readonly string _siteId = AzureAppServiceEnvironmentResource.AppId(resourceName);
    private readonly string _containerId = AzureAppServiceEnvironmentResource.MainContainerId(resourceName);

    /// <summary>
    /// Whether an app setting is for pulling from a private registry the classic way. Site containers don't read those:
    /// https://learn.microsoft.com/azure/app-service/configure-sidecar#what-are-the-differences-for-sidecar-enabled-custom-containers
    /// </summary>
    public static bool IsRegistrySetting(string name) => name.StartsWith("DOCKER_REGISTRY_SERVER_", StringComparison.OrdinalIgnoreCase);

    public const string RegistryReason = "it has DOCKER_REGISTRY_SERVER_* settings";

    /// <summary>Adds the main site container, for callbacks to change.</summary>
    public void AddContainer(PulumiProgram program, string acrPull)
    {
        _derived = Derive(new PulumiInfrastructure(program));
        var properties = new Dictionary<string, object?>
        {
            ["name"] = $"${{{_siteId}.name}}",
            ["containerName"] = "main",
            ["isMain"] = true,
        };
        foreach (var (key, value) in _derived)
            if (value is not null) properties[key] = value;
        program.AddAppResource(_containerId, new()
        {
            ["type"] = ContainerType,
            ["properties"] = properties,
            ["options"] = new Dictionary<string, object?> { ["dependsOn"] = new List<object?> { $"${{{acrPull}}}" } },
        });
    }

    /// <summary>
    /// Runs after the callbacks. Switches the site to its site container with the telemetry sidecar, or, when that would not run the
    /// app, removes the container and leaves the site as it is. Returns why the app gets no sidecar, or null when it does.
    /// </summary>
    /// <param name="program">The program.</param>
    /// <param name="dashboardHost">The dashboard's host name.</param>
    /// <param name="clientId">Client id of the apps' identity, which the dashboard accepts telemetry from.</param>
    /// <param name="reason">Why the app can't have the sidecar, when that is known already.</param>
    public string? Complete(PulumiProgram program, string dashboardHost, string clientId, string? reason)
    {
        var infra = new PulumiInfrastructure(program);
        var site = infra.TryGetResource(_siteId);
        var container = infra.TryGetResource(_containerId);

        reason ??= site is null ? "its site was removed" : container is null ? "its site container was removed" : ClassicReason(infra, site);
        if (reason is not null || site is null || container is null)
        {
            program.Resources.Remove(_containerId);
            return reason;
        }

        // What a callback changed on the site also goes to the container, unless the callback changed it there as well.
        foreach (var (key, value) in Derive(infra))
            if (!Equals(value, _derived[key]) && Equals(container.Get(key), _derived[key]))
                container.Set(key, value);

        // Copied, because a callback may have given the same siteConfig to a deployment slot, which has no site container.
        var siteConfig = new Dictionary<string, object?>((Dictionary<string, object?>)site.Get("siteConfig")!) { ["linuxFxVersion"] = SiteContainers };
        site.Set("siteConfig", siteConfig);

        // Settings a callback replaced with an expression are left alone, and so is an endpoint that isn't the environment's.
        if (siteConfig.GetValueOrDefault("appSettings") is not IEnumerable<object?> current) return null;
        var settings = current.Select(s => IsAdded(s) && NameOf(s) == OtlpEndpoint && Equals(((IDictionary)s!)["value"], ClassicEndpoint(dashboardHost))
            ? Setting(OtlpEndpoint, SidecarEndpoint) : s).ToList();
        // The sidecar sends on to the dashboard, signed in as the apps' identity (ALLOWED_MANAGED_IDENTITIES).
        foreach (var (name, value) in new[]
                 {
                     ("WEBSITE_ENABLE_ASPIRE_OTEL_SIDECAR", "true"),
                     ("OTEL_COLLECTOR_URL", $"https://{dashboardHost}"),
                     ("OTEL_CLIENT_ID", clientId),
                 })
            if (!settings.Any(s => string.Equals(NameOf(s), name, StringComparison.OrdinalIgnoreCase)))
                settings.Add(Setting(name, value));
        siteConfig["appSettings"] = settings;
        return null;
    }

    /// <summary>Where an app without the sidecar sends its telemetry.</summary>
    public static string ClassicEndpoint(string dashboardHost) => $"https://{dashboardHost}:443";

    /// <summary>Removes the environment's settings that a callback added again, so that no name is there twice.</summary>
    public void RemoveRepeatedSettings(PulumiProgram program)
    {
        if (new PulumiInfrastructure(program).TryGetResource(_siteId)?.Get("siteConfig.appSettings") is not List<object?> settings) return;
        settings.RemoveAll(s => IsAdded(s) && settings.Any(o => !IsAdded(o) && string.Equals(NameOf(o), NameOf(s), StringComparison.OrdinalIgnoreCase)));
    }

    private static Dictionary<string, object?> Setting(string name, string value) => new() { ["name"] = name, ["value"] = value };

    private bool IsAdded(object? setting) => addedSettings.Any(s => ReferenceEquals(s, setting));

    private string? ClassicReason(PulumiInfrastructure infra, PulumiResourceNode site)
    {
        if (Settings(infra, site).Any(s => IsRegistrySetting(s.Name))) return RegistryReason;

        // Sidecars are not yet supported there: https://learn.microsoft.com/azure/app-service/migrate-sidecar-multi-container-apps
        if (site.Get("hostingEnvironmentProfile") is not null
            || infra.GetResources("azure-native:web:AppServicePlan").Any(p =>
                p.Get("hostingEnvironmentProfile") is not null && $"{site.Get("serverFarmId")}" == p.Ref("id")))
            return "it runs in an App Service Environment";

        // A callback may already run the app in another way, such as with a main site container of its own.
        var version = site.Get("siteConfig.linuxFxVersion") as string;
        if (string.Equals(version, SiteContainers, StringComparison.OrdinalIgnoreCase)
                ? infra.GetResources(ContainerType).Any(c => c.Id != _containerId && IsOf(c, site) && c.Get("isMain") is true or "true")
                : version?.StartsWith(Docker, StringComparison.OrdinalIgnoreCase) != true)
            return "its linuxFxVersion was changed";

        return null;
    }

    private Dictionary<string, object?> Derive(PulumiInfrastructure infra)
    {
        var site = infra.GetResource(_siteId);
        var identity = site.Get("siteConfig.acrUserManagedIdentityID");
        var pullsWithIdentity = site.Get("siteConfig.acrUseManagedIdentityCreds") is true or "true";
        var port = Settings(infra, site).LastOrDefault(s => string.Equals(s.Name, "WEBSITES_PORT", StringComparison.OrdinalIgnoreCase)).Value;
        return new()
        {
            ["resourceGroupName"] = site.Get("resourceGroupName"),
            ["image"] = site.Get("siteConfig.linuxFxVersion") is string version && version.StartsWith(Docker, StringComparison.OrdinalIgnoreCase)
                ? version[Docker.Length..] : _derived.GetValueOrDefault("image"),
            ["targetPort"] = port is string or int ? Convert.ToString(port, CultureInfo.InvariantCulture) : targetPort.ToString(CultureInfo.InvariantCulture),
            ["startUpCommand"] = site.Get("siteConfig.appCommandLine"),
            ["authType"] = !pullsWithIdentity ? null : identity is null ? "SystemAssigned" : "UserAssigned",
            ["userManagedIdentityClientId"] = pullsWithIdentity ? identity : null,
        };
    }

    // The site's own settings, and those of a resource that sets them separately.
    private static IEnumerable<(string Name, object? Value)> Settings(PulumiInfrastructure infra, PulumiResourceNode site)
    {
        if (site.Get("siteConfig.appSettings") is IEnumerable own and not string)
            foreach (var setting in own)
                if (NameOf(setting) is { } name) yield return (name, ((IDictionary)setting!)["value"]);

        foreach (var separate in infra.GetResources(SettingsType).Where(s => IsOf(s, site)))
            if (separate.Get("properties") is IDictionary values)
                foreach (DictionaryEntry value in values) yield return ((string)value.Key, value.Value);
    }

    private static bool IsOf(PulumiResourceNode child, PulumiResourceNode site) =>
        child.Get("name") is { } name && (name.Equals(site.Ref("name")) || name.Equals(site.Get("name")));

    private static string? NameOf(object? setting) => setting is IDictionary values && values.Contains("name") ? values["name"] as string : null;
}
