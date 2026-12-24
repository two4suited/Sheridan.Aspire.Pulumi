using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Sheridan.Aspire.Pulumi.Azure;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Storage;

namespace Sheridan.Aspire.Pulumi.Azure.Functions;

/// <summary>Pulumi equivalents of the Aspire.Hosting.Azure.Functions extension methods.</summary>
public static class AzureFunctionsProjectResourceExtensions
{
    /// <summary>Prefix of the implicit host storage account name, as in the official integration.</summary>
    internal const string DefaultHostStorageName = "funcstorage";

    /// <summary>The container port Functions listens on when deployed (the .NET image default, not the Functions image's 80).</summary>
    private const int DeployedPort = 8080;

    private sealed class FunctionsProjectMetadata(string projectPath) : IProjectMetadata
    {
        private string? _resolved;

        public string ProjectPath => _resolved ??= Resolve(projectPath);

        public bool SuppressBuild => false;

        private static string Resolve(string path)
        {
            if (!Directory.Exists(path)) return path;
            var files = Directory.GetFiles(path, "*.csproj", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true });
            return files.Length == 1 ? Path.GetFullPath(files[0]) : path;
        }
    }

    /// <summary>
    /// Adds an Azure Functions project (the equivalent of AddAzureFunctionsProject). By default an implicit Pulumi-provisioned
    /// storage account (<c>funcstorage&lt;hash&gt;</c>, Azurite in run mode) is the Functions host storage; use
    /// <see cref="WithHostStorage"/> to choose another. <paramref name="resourceGroup"/> is the group of the implicit account
    /// (of the first project that adds it); the app itself is deployed with its compute environment. Deployed to Container Apps or App Service, it is created as a function app;
    /// on App Service the project also needs <c>&lt;ContainerUser&gt;root&lt;/ContainerUser&gt;</c>.
    /// </summary>
    public static IResourceBuilder<AzureFunctionsProjectResource> AddPulumiAzureFunctionsProject<TProject>(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup) where TProject : IProjectMetadata, new() =>
        AddCore(builder, new AzureFunctionsProjectResource(name), resourceGroup, new TProject());

    /// <summary>Adds an Azure Functions project by project file (or directory) path, relative to the AppHost directory.</summary>
    public static IResourceBuilder<AzureFunctionsProjectResource> AddPulumiAzureFunctionsProject(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup, string projectPath)
    {
        projectPath = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, projectPath)
            .Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));
        return AddCore(builder, new AzureFunctionsProjectResource(name), resourceGroup, new FunctionsProjectMetadata(projectPath));
    }

    /// <summary>Alias of <see cref="AddPulumiAzureFunctionsProject{TProject}"/>.</summary>
    public static IResourceBuilder<AzureFunctionsProjectResource> AddPulumiFunctionsProject<TProject>(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup) where TProject : IProjectMetadata, new() =>
        builder.AddPulumiAzureFunctionsProject<TProject>(name, resourceGroup);

    /// <summary>Alias of <see cref="AddPulumiAzureFunctionsProject(IDistributedApplicationBuilder, string, IResourceBuilder{PulumiAzureResourceGroupResource}, string)"/>.</summary>
    public static IResourceBuilder<AzureFunctionsProjectResource> AddPulumiFunctionsProject(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup, string projectPath) =>
        builder.AddPulumiAzureFunctionsProject(name, resourceGroup, projectPath);

    private static IResourceBuilder<AzureFunctionsProjectResource> AddCore(
        IDistributedApplicationBuilder builder, AzureFunctionsProjectResource resource,
        IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup, IProjectMetadata metadata)
    {
        var hash = builder.Configuration["AppHost:ProjectNameSha256"];
        var storageName = DefaultHostStorageName + (string.IsNullOrEmpty(hash) ? "" : hash[..Math.Min(5, hash.Length)].ToLowerInvariant());
        var storage = builder.Resources.OfType<AzureStorageResource>().FirstOrDefault(r => r.Name == storageName)
            ?? builder.AddPulumiStorage(storageName, resourceGroup).RunAsEmulator().Resource;
        resource.HostStorage = storage;

        builder.Eventing.Subscribe<BeforeStartEvent>((e, _) =>
        {
            var implicitStorageUsed = false;
            foreach (var fn in e.Model.Resources.OfType<AzureFunctionsProjectResource>())
            {
                if (fn.HostStorage == storage) implicitStorageUsed = true;
                // Referencing the account is what makes the Storage integration grant the compute identity the data roles.
                if (fn.HostStorage is not null)
                {
                    builder.CreateResourceBuilder(fn).WithReferenceRelationship(fn.HostStorage);
                    // The storage package's own wait runs before this relationship exists, so wait for Azurite here.
                    if (fn.HostStorage.Emulator is not null && !fn.Annotations.OfType<WaitAnnotation>().Any(w => w.Resource == fn.HostStorage))
                        fn.Annotations.Add(new WaitAnnotation(fn.HostStorage, WaitType.WaitUntilHealthy));
                }
            }

            if (!implicitStorageUsed)
            {
                e.Model.Resources.Remove(storage);
                if (storage.Emulator is { } emulator) e.Model.Resources.Remove(emulator);
            }
            else if (storage.Stack is null)
            {
                // The implicit account lives in the (single) stack of the model unless WithPulumiStack was called on the project.
                storage.Stack = e.Model.FindPulumiStack(storage);
            }

            if (implicitStorageUsed && !storage.NameOverrides.ContainsKey((AzureNameKind.StorageAccount, null)))
            {
                // Name the implicit host storage after the app instead of the internal 'funcstorage<hash>' resource name:
                // {project}{functions project | 'functions'}host{stack}. The Pulumi/Aspire resource name (its logical id) is unchanged.
                var users = e.Model.Resources.OfType<AzureFunctionsProjectResource>().Where(f => f.HostStorage == storage).ToList();
                var s = storage.Stack;
                if (s is not null)
                    storage.NameOverrides[(AzureNameKind.StorageAccount, null)] =
                        AzureNaming.Compose(AzureNameKind.StorageAccount, s.ProjectName, users.Count == 1 ? users[0].Name : "functions", s.StackName, "host", s.UniqueNameSeed);
            }
            return Task.CompletedTask;
        });

        var fn = builder.AddResource(resource)
            .WithAnnotation<IProjectMetadata>(metadata)
            .WithAnnotation(new AzureFunctionsAnnotation())
            .WithAnnotation(new PulumiFunctionAppAnnotation())
            // Container app: kind=functionapp (KEDA rules follow the triggers), HTTP ingress, scale without the 1/1 cap.
            .WithAnnotation(new PulumiContainerAppCustomizationAnnotation(ConfigureContainerApp) { RemovesDefaultMaxReplicas = true })
            .WithEnvironment(context =>
            {
                context.EnvironmentVariables["OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY"] = "in_memory";
                context.EnvironmentVariables["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] = "true";
                context.EnvironmentVariables["FUNCTIONS_WORKER_RUNTIME"] = "dotnet-isolated";
                context.EnvironmentVariables["AzureFunctionsJobHost__telemetryMode"] = "OpenTelemetry";
                if (context.ExecutionContext.IsPublishMode)
                    context.EnvironmentVariables["ASPNETCORE_URLS"] = $"http://+:{DeployedPort}";
                if (resource.HostStorage is { } host)
                    ((IPulumiFunctionsBindingSource)host).ApplyFunctionsConfiguration(context.EnvironmentVariables, "AzureWebJobsStorage");
            })
            .WithOtlpExporter();

        if (builder.ExecutionContext.IsRunMode)
            fn.WithRequiredCommand("func", "https://learn.microsoft.com/azure/azure-functions/functions-run-local#install-the-azure-functions-core-tools");

        return fn.WithFunctionsHttpEndpoint();
    }

    private static IResourceBuilder<AzureFunctionsProjectResource> WithFunctionsHttpEndpoint(this IResourceBuilder<AzureFunctionsProjectResource> builder)
    {
        if (builder.ApplicationBuilder.ExecutionContext.IsPublishMode)
            return builder.WithHttpEndpoint(targetPort: DeployedPort);

        // Run mode: the host picks a free port and passes it to `func host start` as --port.
        return builder.WithHttpEndpoint(isProxied: true).WithArgs(context =>
        {
            var endpoint = builder.Resource.GetEndpoint("http");
            context.Args.Add("--port");
            context.Args.Add(endpoint.Property(EndpointProperty.TargetPort));
        });
    }

    /// <summary>Sets <c>kind: functionapp</c>, <c>http</c> ingress transport.</summary>
    private static void ConfigureContainerApp(Dictionary<string, object?> app)
    {
        if (app["properties"] is not Dictionary<string, object?> props) return;
        props["kind"] = "functionapp";
        if (props.TryGetValue("configuration", out var cfg) && cfg is Dictionary<string, object?> c
            && c.TryGetValue("ingress", out var ing) && ing is Dictionary<string, object?> ingress)
            ingress["transport"] = "http";
    }

    /// <summary>
    /// Uses <paramref name="storage"/> as the Functions host storage instead of the implicit account (the equivalent of WithHostStorage).
    /// The account must be bound to a Pulumi stack (<c>WithPulumiStack</c>) when the model has more than one.
    /// </summary>
    public static IResourceBuilder<AzureFunctionsProjectResource> WithHostStorage(
        this IResourceBuilder<AzureFunctionsProjectResource> builder, IResourceBuilder<AzureStorageResource> storage)
    {
        builder.Resource.HostStorage = storage.Resource;
        return builder;
    }

    /// <summary>
    /// Binds the implicit host storage account to a Pulumi stack (use <c>WithPulumiStack</c> on the storage itself when
    /// <see cref="WithHostStorage"/> supplies one).
    /// </summary>
    public static IResourceBuilder<AzureFunctionsProjectResource> WithPulumiStack(
        this IResourceBuilder<AzureFunctionsProjectResource> builder, IResourceBuilder<PulumiStackResource> stack)
    {
        if (builder.Resource.HostStorage is { Stack: null } host) host.Stack = stack.Resource;
        return builder;
    }

    /// <summary>
    /// Connects triggers and bindings to <paramref name="source"/>: sets <c>{connectionName}__blobServiceUri</c>,
    /// <c>{connectionName}__fullyQualifiedNamespace</c>, <c>{connectionName}__accountEndpoint</c> and so on, which the Functions host reads
    /// for identity-based connections, and the settings of the Aspire client integrations. References to other resources set
    /// <c>ConnectionStrings__{name}</c>.
    /// </summary>
    /// <param name="connectionName">Value of the trigger's <c>Connection</c> property; the name of the resource by default.</param>
    public static IResourceBuilder<AzureFunctionsProjectResource> WithReference<TSource>(
        this IResourceBuilder<AzureFunctionsProjectResource> destination, IResourceBuilder<TSource> source, string? connectionName = null)
        where TSource : IPulumiFunctionsBindingSource
    {
        ArgumentNullException.ThrowIfNull(source);
        // The default ConnectionStrings__{name} key conflicts with Functions' expectation that single-valued ConnectionStrings
        // entries are connection strings, so the settings are injected as {name}__blobServiceUri etc. (+ Aspire client keys).
        destination.WithReferenceRelationship(source.Resource);
        return destination.WithEnvironment(context =>
            source.Resource.ApplyFunctionsConfiguration(context.EnvironmentVariables, connectionName ?? source.Resource.Name));
    }

    // Called by Aspire's WithReference for app hosts that aren't written in C#; C# binds to the overload above.
    internal static IResourceBuilder<AzureFunctionsProjectResource>? TryWithReference(
        IResourceBuilder<AzureFunctionsProjectResource> destination, IResourceBuilder<IResource> source, string? connectionName, bool optional, string? name)
    {
        if (source.Resource is not IPulumiFunctionsBindingSource binding) return null;
        if (optional) throw new InvalidOperationException("Optional references are not supported for Azure Functions resources.");
        if (name is not null) throw new InvalidOperationException("Named service references are not supported for Azure Functions resources.");
        return destination.WithReference(destination.ApplicationBuilder.CreateResourceBuilder(binding), connectionName);
    }
}
