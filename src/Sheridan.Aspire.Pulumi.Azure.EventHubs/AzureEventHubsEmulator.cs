using System.Text.Json.Nodes;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Sheridan.Aspire.Pulumi.Azure.EventHubs;

/// <summary>The Azure Event Hubs emulator container added by <c>RunAsEmulator</c> (run mode only).</summary>
public sealed class AzureEventHubsEmulatorResource(AzureEventHubsResource innerResource)
    : ContainerResource(innerResource.Name + "-emulator")
{
    internal const string EndpointName = "emulator";
    internal const string HealthEndpointName = "emulator-health";
    internal const string ConfigFilesPath = "/Eventhubs_Emulator/ConfigFiles";
    internal const string ConfigFile = "Config.json";
    /// <summary>The only namespace name the emulator supports.</summary>
    internal const string NamespaceName = "emulatorNs1";

    public AzureEventHubsResource InnerResource { get; } = innerResource;

    /// <summary>The Azurite container the emulator stores its data and checkpoints in.</summary>
    public ContainerResource? Storage { get; internal set; }

    internal string? ConfigurationFilePath { get; set; }
    internal List<Action<JsonNode>> ConfigurationCallbacks { get; } = [];

    internal ReferenceExpression ConnectionString => ReferenceExpression.Create(
        $"Endpoint=sb://{new EndpointReference(this, EndpointName).Property(EndpointProperty.HostAndPort)};SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true");

    /// <summary>The emulator's <c>Config.json</c> for the declared hubs and consumer groups.</summary>
    internal JsonNode CreateConfiguration()
    {
        var entities = new JsonArray();
        foreach (var hub in InnerResource.Hubs)
        {
            var groups = new JsonArray();
            foreach (var group in hub.ConsumerGroups)
                groups.Add((JsonNode)new JsonObject { ["Name"] = group.ConsumerGroupName });
            entities.Add((JsonNode)new JsonObject
            {
                ["Name"] = hub.HubName,
                // The emulator requires it.
                ["PartitionCount"] = hub.PartitionCount ?? 1,
                ["ConsumerGroups"] = groups,
            });
        }

        return new JsonObject
        {
            ["UserConfig"] = new JsonObject
            {
                ["NamespaceConfig"] = new JsonArray(new JsonObject { ["Type"] = "EventHub", ["Name"] = NamespaceName, ["Entities"] = entities }),
                ["LoggingConfig"] = new JsonObject { ["Type"] = "File" },
            },
        };
    }
}

public static class AzureEventHubsEmulatorExtensions
{
    internal const string EmulatorImage = "azure-messaging/eventhubs-emulator";
    internal const string EmulatorTag = "2.2.1";

    /// <summary>
    /// Runs the Azure Event Hubs emulator (and the Azurite container it needs) locally instead of connecting to the
    /// Pulumi-provisioned namespace. The hubs and consumer groups declared on the resource are written to the emulator's
    /// <c>Config.json</c>. No effect in publish mode. Mirrors <c>RunAsEmulator</c>.
    /// </summary>
    public static IResourceBuilder<AzureEventHubsResource> RunAsEmulator(
        this IResourceBuilder<AzureEventHubsResource> builder,
        Action<IResourceBuilder<AzureEventHubsEmulatorResource>>? configureContainer = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.ApplicationBuilder.ExecutionContext.IsPublishMode) return builder;
        if (builder.Resource.RunAsExistingHost is not null)
            throw new InvalidOperationException($"'{builder.Resource.Name}' is already configured with RunAsExisting.");
        if (builder.Resource.IsEmulator)
            throw new InvalidOperationException("The Azure Event Hubs resource is already configured to run as an emulator.");

        var app = builder.ApplicationBuilder;
        var emulator = new AzureEventHubsEmulatorResource(builder.Resource);
        var emulatorBuilder = app.AddResource(emulator)
            .WithImage(EmulatorImage, EmulatorTag)
            .WithImageRegistry("mcr.microsoft.com")
            .WithEndpoint(targetPort: 5672, name: AzureEventHubsEmulatorResource.EndpointName)
            .WithHttpEndpoint(targetPort: 5300, name: AzureEventHubsEmulatorResource.HealthEndpointName)
            .WithHttpHealthCheck("/health", endpointName: AzureEventHubsEmulatorResource.HealthEndpointName)
            .WithParentRelationship(builder)
            .ExcludeFromManifest();
        emulatorBuilder.WithEndpoint(AzureEventHubsEmulatorResource.HealthEndpointName, e => e.ExcludeReferenceEndpoint = true);

        var storage = app.AddResource(new ContainerResource($"{builder.Resource.Name}-storage"))
            .WithImage("azure-storage/azurite", "3.37.0")
            .WithImageRegistry("mcr.microsoft.com")
            .WithHttpEndpoint(targetPort: 10000, name: "blob")
            .WithHttpEndpoint(targetPort: 10001, name: "queue")
            .WithHttpEndpoint(targetPort: 10002, name: "table")
            .WithArgs("azurite", "-l", "/data", "--blobHost", "0.0.0.0", "--queueHost", "0.0.0.0", "--tableHost", "0.0.0.0",
                "--disableProductStyleUrl", "--skipApiVersionCheck")
            // An anonymous request to a running Azurite is a bad request.
            .WithHttpHealthCheck("/", statusCode: 400, endpointName: "blob")
            .WithParentRelationship(builder)
            .ExcludeFromManifest();
        emulator.Storage = storage.Resource;

        emulatorBuilder
            .WithEnvironment(context =>
            {
                // Defaults only, so values set by the caller always win.
                context.EnvironmentVariables.TryAdd("ACCEPT_EULA", "Y");
                context.EnvironmentVariables.TryAdd("BLOB_SERVER", storage.GetEndpoint("blob").Property(EndpointProperty.HostAndPort));
                context.EnvironmentVariables.TryAdd("METADATA_SERVER", storage.GetEndpoint("table").Property(EndpointProperty.HostAndPort));
            })
            // The emulator gives up if Azurite isn't answering yet.
            .WaitFor(storage);

        // Declared hubs may still change after RunAsEmulator(), so the config file is produced when the container is created.
        emulatorBuilder.WithContainerFiles(AzureEventHubsEmulatorResource.ConfigFilesPath, (_, _) =>
        {
            if (emulator.ConfigurationFilePath is { } path)
                return Task.FromResult<IEnumerable<ContainerFileSystemItem>>(
                    [new ContainerFile { Name = AzureEventHubsEmulatorResource.ConfigFile, SourcePath = path }]);

            var config = emulator.CreateConfiguration();
            foreach (var configure in emulator.ConfigurationCallbacks) configure(config);
            // The emulator crashes on an empty list, with a stack trace that doesn't say what to do.
            if (config["UserConfig"]?["NamespaceConfig"] is JsonArray namespaces
                && namespaces.Any(n => n?["Entities"] is not JsonArray { Count: > 0 }))
                throw new InvalidOperationException(
                    $"The Azure Event Hubs emulator needs at least one event hub: add one to '{emulator.InnerResource.Name}' with AddHub.");
            return Task.FromResult<IEnumerable<ContainerFileSystemItem>>(
                [new ContainerFile { Name = AzureEventHubsEmulatorResource.ConfigFile, Contents = config.ToJsonString(new() { WriteIndented = true }) }]);
        });

        builder.Resource.Emulator = emulator;
        LocalContainerState.Follow(app, builder.Resource, emulator);
        foreach (var hub in builder.Resource.Hubs)
        {
            FollowEmulator(app, builder.Resource, hub);
            foreach (var group in hub.ConsumerGroups) FollowEmulator(app, builder.Resource, group);
        }

        configureContainer?.Invoke(emulatorBuilder);
        // The Azurite container lives and dies with the emulator that owns it.
        storage.WithLifetimeOf(emulatorBuilder);
        return builder;
    }

    /// <summary>Gives a hub or consumer group the emulator's state; does nothing without an emulator.</summary>
    internal static void FollowEmulator(IDistributedApplicationBuilder appBuilder, AzureEventHubsResource parent, IResource child)
    {
        if (parent.Emulator is { } emulator) LocalContainerState.Follow(appBuilder, child, emulator);
    }

    /// <summary>Uses a hand-written emulator <c>Config.json</c> instead of one generated from the declared hubs.</summary>
    public static IResourceBuilder<AzureEventHubsEmulatorResource> WithConfigurationFile(
        this IResourceBuilder<AzureEventHubsEmulatorResource> builder, string path)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(path);
        builder.Resource.ConfigurationFilePath = path;
        return builder;
    }

    /// <summary>Alters the generated emulator <c>Config.json</c> document.</summary>
    public static IResourceBuilder<AzureEventHubsEmulatorResource> WithConfiguration(
        this IResourceBuilder<AzureEventHubsEmulatorResource> builder, Action<JsonNode> configJson)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configJson);
        builder.Resource.ConfigurationCallbacks.Add(configJson);
        return builder;
    }

    /// <summary>Sets the host port of the emulator's AMQP endpoint (a random port is used otherwise).</summary>
    public static IResourceBuilder<AzureEventHubsEmulatorResource> WithHostPort(
        this IResourceBuilder<AzureEventHubsEmulatorResource> builder, int? port)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.WithEndpoint(AzureEventHubsEmulatorResource.EndpointName, e => e.Port = port);
    }
}
