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
        appBuilder.Eventing.Subscribe<BeforeStartEvent>((@event, ct) =>
        {
            AddWaits(@event.Model.Resources, resource, local, container);

            var notifications = @event.Services.GetRequiredService<ResourceNotificationService>();
            var stopping = @event.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
            var ready = false;

            // Subscribed this late to run after the ready handlers of the app model (such as one that seeds the container).
            appBuilder.Eventing.Subscribe<ResourceReadyEvent>(local, (_, _) =>
            {
                Volatile.Write(ref ready, true);
                return PublishAsync(notifications, resource, KnownResourceStates.Running);
            });

            _ = Task.Run(WatchAsync, CancellationToken.None);
            return Task.CompletedTask;

            async Task WatchAsync()
            {
                try
                {
                    var failed = new HashSet<IResource>();
                    await foreach (var update in notifications.WatchAsync(stopping).ConfigureAwait(false))
                    {
                        if (update.Resource != local && update.Resource != container) continue;
                        var state = update.Snapshot.State?.Text;
                        // Only on a transition, not for every update while the container stays failed.
                        if (IsStopped(state) || state == KnownResourceStates.RuntimeUnhealthy)
                        {
                            // A stopped container gets a new ready event when it starts again; an unhealthy runtime doesn't cause one.
                            if (IsStopped(state)) Volatile.Write(ref ready, false);
                            if (failed.Add(update.Resource))
                                await PublishAsync(notifications, resource, KnownResourceStates.FailedToStart).ConfigureAwait(false);
                        }
                        else if (failed.Remove(update.Resource) && failed.Count == 0 && Volatile.Read(ref ready))
                            await PublishAsync(notifications, resource, KnownResourceStates.Running).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { }
            }
        });
    }

    private static bool IsStopped(string? state) =>
        state == KnownResourceStates.FailedToStart || state == KnownResourceStates.Exited || state == KnownResourceStates.Finished;

    private static void AddWaits(IEnumerable<IResource> resources, IResource resource, IResource local, IResource? container)
    {
        // As WaitFor does, also for the parent: a database is only usable once the ready handlers of its server ran.
        IResource[] targets = resource is IResourceWithParent { Parent: var parent } ? [parent, resource] : [resource];
        foreach (var dependent in resources)
        {
            if (targets.Contains(dependent) || dependent == local || dependent == container
                || !dependent.Annotations.OfType<ResourceRelationshipAnnotation>().Any(a => a.Type == "Reference" && a.Resource == resource)) continue;
            foreach (var target in targets)
                if (!dependent.Annotations.OfType<WaitAnnotation>().Any(w => w.Resource == target))
                    dependent.Annotations.Add(new WaitAnnotation(target, WaitType.WaitUntilHealthy));
        }
    }

    private static Task PublishAsync(ResourceNotificationService notifications, IResource resource, string state) =>
        notifications.PublishUpdateAsync(resource, s => s with
        {
            State = new ResourceStateSnapshot(state, state == KnownResourceStates.Running ? KnownResourceStateStyles.Success : KnownResourceStateStyles.Error),
        });
}
