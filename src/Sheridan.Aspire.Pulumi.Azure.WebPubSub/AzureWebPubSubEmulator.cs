using System.Text.Json.Nodes;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Sheridan.Aspire.Pulumi.Azure.WebPubSub;

/// <summary>The Azure Web PubSub emulator container added by <c>RunAsEmulator</c> (run mode only).</summary>
public sealed class AzureWebPubSubEmulatorResource(AzureWebPubSubResource innerResource)
    : ContainerResource(innerResource.Name + "-emulator")
{
    internal const string EndpointName = "emulator";
    internal const string ConfigFilesPath = "/app";
    internal const string ConfigFile = "appsettings.json";
    /// <summary>The key the emulator is started with, as in the official integration; it is a placeholder, not a secret.</summary>
    internal const string AccessKey = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789ABCDEFGH";

    public AzureWebPubSubResource InnerResource { get; } = innerResource;

    internal EndpointReferenceExpression Url => new EndpointReference(this, EndpointName).Property(EndpointProperty.Url);

    /// <summary>
    /// The emulator's settings for the declared hubs and event handlers. URLs are resolved as the emulator container sees them.
    /// </summary>
    internal async Task<JsonNode> CreateConfigurationAsync(DistributedApplicationExecutionContext executionContext, CancellationToken cancellationToken)
    {
        var context = new ValueProviderContext { Caller = this, ExecutionContext = executionContext };
        var hubs = new JsonObject();
        foreach (var hub in InnerResource.Hubs)
        {
            var handlers = new JsonArray();
            foreach (var handler in hub.EventHandlers)
            {
                if (handler.Auth is not null)
                    throw new NotSupportedException($"The Web PubSub emulator does not support event handler authentication for hub '{hub.Name}'.");
                handlers.Add((JsonNode)new JsonObject
                {
                    ["UrlTemplate"] = await handler.UrlTemplate.GetValueAsync(context, cancellationToken).ConfigureAwait(false),
                    ["EventPattern"] = handler.UserEventPattern,
                    ["SystemEvents"] = new JsonArray((handler.SystemEvents ?? []).Select(e => (JsonNode?)JsonValue.Create(e)).ToArray()),
                });
            }
            hubs[hub.HubName] = new JsonObject { ["EventHandlers"] = handlers };
        }

        return new JsonObject { ["WebPubSub"] = new JsonObject { ["Hubs"] = hubs } };
    }
}

public static class AzureWebPubSubEmulatorExtensions
{
    /// <summary>
    /// Runs the Azure Web PubSub emulator locally instead of connecting to the Pulumi-provisioned service. The hubs and event
    /// handlers declared on the resource are configured in the emulator; event handler authentication is not supported.
    /// No effect in publish mode. Mirrors <c>RunAsEmulator</c>.
    /// </summary>
    public static IResourceBuilder<AzureWebPubSubResource> RunAsEmulator(
        this IResourceBuilder<AzureWebPubSubResource> builder,
        Action<IResourceBuilder<AzureWebPubSubEmulatorResource>>? configureContainer = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.ApplicationBuilder.ExecutionContext.IsPublishMode) return builder;
        if (builder.Resource.RunAsExistingHost is not null)
            throw new InvalidOperationException($"'{builder.Resource.Name}' is already configured with RunAsExisting.");
        if (builder.Resource.IsEmulator)
            throw new InvalidOperationException("The Azure Web PubSub resource is already configured to run as an emulator.");

        var app = builder.ApplicationBuilder;
        var emulator = new AzureWebPubSubEmulatorResource(builder.Resource);
        var emulatorBuilder = app.AddResource(emulator)
            .WithImage("webpubsub/emulator", "1.0.0-beta.3")
            .WithImageRegistry("mcr.microsoft.com")
            .WithHttpEndpoint(targetPort: 8080, name: AzureWebPubSubEmulatorResource.EndpointName)
            .WithEnvironment("WebPubSub__AccessKey", AzureWebPubSubEmulatorResource.AccessKey)
            .WithEnvironment(context =>
            {
                // File callbacks are opaque to dependency discovery. Exposing the URL expressions makes Aspire allocate
                // the handlers' endpoints on the container network before the file is written.
                var index = 0;
                foreach (var hub in builder.Resource.Hubs)
                    foreach (var handler in hub.EventHandlers)
                        context.EnvironmentVariables[$"WEBPUBSUB_EVENT_HANDLER_URL_{index++}"] = handler.UrlTemplate;
            })
            .WithHttpHealthCheck("/api/health", endpointName: AzureWebPubSubEmulatorResource.EndpointName)
            .WithParentRelationship(builder)
            .ExcludeFromManifest();

        // Hubs and handlers may still be added after RunAsEmulator(), so the file is produced when the container is created.
        // A file, not environment variables: hub names may contain "__", which configuration treats as a separator.
        emulatorBuilder.WithContainerFiles(AzureWebPubSubEmulatorResource.ConfigFilesPath, async (_, cancellationToken) =>
        {
            var config = await emulator.CreateConfigurationAsync(app.ExecutionContext, cancellationToken).ConfigureAwait(false);
            return [new ContainerFile { Name = AzureWebPubSubEmulatorResource.ConfigFile, Contents = config.ToJsonString() }];
        });

        builder.Resource.Emulator = emulator;
        LocalContainerState.Follow(app, builder.Resource, emulator);
        foreach (var hub in builder.Resource.Hubs) LocalContainerState.Follow(app, hub, emulator);
        configureContainer?.Invoke(emulatorBuilder);
        return builder;
    }
}
