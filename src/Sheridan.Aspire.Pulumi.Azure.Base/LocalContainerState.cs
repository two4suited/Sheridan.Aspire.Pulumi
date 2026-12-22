using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>
/// Run-mode state of a Pulumi resource that a local container replaces (<c>RunAsContainer</c>, <c>RunAsEmulator</c>). Nothing else
/// publishes a state for it, so it would stay Unknown and <c>WaitFor</c> would never complete.
/// </summary>
internal static class LocalContainerState
{
    /// <summary>
    /// Makes <paramref name="resource"/> Running when <paramref name="local"/> is ready and FailedToStart when <paramref name="local"/> or
    /// <paramref name="container"/> fails or stops, and makes anything that references <paramref name="resource"/> wait for it.
    /// </summary>
    /// <param name="appBuilder">The application.</param>
    /// <param name="resource">The Pulumi resource (or a child of it) that apps reference.</param>
    /// <param name="local">Its local counterpart: the container itself, or a child of it such as a database.</param>
    /// <param name="container">The container that runs <paramref name="local"/>, when that is a child.</param>
    internal static void Follow(IDistributedApplicationBuilder appBuilder, IResource resource, IResource local, IResource? container = null)
    {
        appBuilder.Eventing.Subscribe<ResourceReadyEvent>(local, (@event, _) =>
            PublishAsync(@event.Services.GetRequiredService<ResourceNotificationService>(), resource, KnownResourceStates.Running));

        appBuilder.Eventing.Subscribe<BeforeStartEvent>((@event, ct) =>
        {
            AddWaits(@event.Model.Resources, resource, local, container);

            var notifications = @event.Services.GetRequiredService<ResourceNotificationService>();
            var stopping = @event.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
            _ = Task.Run(() => WatchFailuresAsync(notifications, resource, local, container, stopping), CancellationToken.None);
            return Task.CompletedTask;
        });
    }

    internal static void AddWaits(IEnumerable<IResource> resources, IResource resource, IResource local, IResource? container)
    {
        foreach (var dependent in resources)
        {
            if (dependent == resource || dependent == local || dependent == container) continue;
            if (dependent.Annotations.OfType<ResourceRelationshipAnnotation>().Any(a => a.Type == "Reference" && a.Resource == resource)
                && !dependent.Annotations.OfType<WaitAnnotation>().Any(w => w.Resource == resource))
                dependent.Annotations.Add(new WaitAnnotation(resource, WaitType.WaitUntilHealthy));
        }
    }

    internal static async Task WatchFailuresAsync(
        ResourceNotificationService notifications, IResource resource, IResource local, IResource? container, CancellationToken cancellationToken)
    {
        try
        {
            var failed = new HashSet<IResource>();
            await foreach (var update in notifications.WatchAsync(cancellationToken).ConfigureAwait(false))
            {
                if (update.Resource != local && update.Resource != container) continue;
                var isFailure = update.Snapshot.State?.Text is { } state
                    && (state == KnownResourceStates.FailedToStart || state == KnownResourceStates.Exited
                        || state == KnownResourceStates.Finished || state == KnownResourceStates.RuntimeUnhealthy);
                // Only on the transition, not for every snapshot update while the container stays failed.
                if (!isFailure) failed.Remove(update.Resource);
                else if (failed.Add(update.Resource))
                    await PublishAsync(notifications, resource, KnownResourceStates.FailedToStart).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private static Task PublishAsync(ResourceNotificationService notifications, IResource resource, string state) =>
        notifications.PublishUpdateAsync(resource, s => s with
        {
            State = new ResourceStateSnapshot(state, state == KnownResourceStates.Running ? KnownResourceStateStyles.Success : KnownResourceStateStyles.Error),
        });
}
