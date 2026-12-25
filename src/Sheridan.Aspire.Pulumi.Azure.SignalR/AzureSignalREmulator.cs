using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Sheridan.Aspire.Pulumi.Azure.SignalR;

/// <summary>The Azure SignalR emulator container added by <c>RunAsEmulator</c> (run mode only).</summary>
public sealed class AzureSignalREmulatorResource(AzureSignalRResource innerResource)
    : ContainerResource(innerResource.Name + "-emulator")
{
    internal const string EndpointName = "emulator";
    /// <summary>The key the connection string carries, as in the official integration; it is a placeholder, not a secret.</summary>
    internal const string AccessKey = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789ABCDEFGH";

    public AzureSignalRResource InnerResource { get; } = innerResource;

    internal EndpointReferenceExpression Url => new EndpointReference(this, EndpointName).Property(EndpointProperty.Url);
}

public static class AzureSignalREmulatorExtensions
{
    /// <summary>
    /// Runs the Azure SignalR emulator locally instead of connecting to the Pulumi-provisioned service. The emulator supports only
    /// Serverless mode. No effect in publish mode. Mirrors <c>RunAsEmulator</c>.
    /// </summary>
    public static IResourceBuilder<AzureSignalRResource> RunAsEmulator(
        this IResourceBuilder<AzureSignalRResource> builder,
        Action<IResourceBuilder<AzureSignalREmulatorResource>>? configureContainer = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.ApplicationBuilder.ExecutionContext.IsPublishMode) return builder;
        if (builder.Resource.RunAsExistingHost is not null)
            throw new InvalidOperationException($"'{builder.Resource.Name}' is already configured with RunAsExisting.");
        if (builder.Resource.IsEmulator)
            throw new InvalidOperationException("The Azure SignalR resource is already configured to run as an emulator.");

        var emulator = new AzureSignalREmulatorResource(builder.Resource);
        var emulatorBuilder = builder.ApplicationBuilder.AddResource(emulator)
            .WithImage("signalr/signalr-emulator", "latest")
            .WithImageRegistry("mcr.microsoft.com")
            .WithHttpEndpoint(targetPort: 8888, name: AzureSignalREmulatorResource.EndpointName)
            .WithHttpHealthCheck("/api/health", endpointName: AzureSignalREmulatorResource.EndpointName)
            .WithParentRelationship(builder)
            .ExcludeFromManifest();

        builder.Resource.Emulator = emulator;
        LocalContainerState.Follow(builder.ApplicationBuilder, builder.Resource, emulator);
        configureContainer?.Invoke(emulatorBuilder);
        return builder;
    }
}
