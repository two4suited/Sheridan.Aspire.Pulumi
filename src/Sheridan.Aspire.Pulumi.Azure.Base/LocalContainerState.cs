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
            var follower = new Follower(notifications, resource, local, container);
            // Subscribed this late to run after the ready handlers of the app model (such as one that seeds the container).
            appBuilder.Eventing.Subscribe<ResourceReadyEvent>(local, (_, runCanceled) =>
                // Aspire cancels it when the container stops, so the event of an earlier run says nothing about this one.
                runCanceled.IsCancellationRequested ? Task.CompletedTask : follower.ReadyAsync());
            _ = Task.Run(() => follower.WatchAsync(stopping), CancellationToken.None);
            return Task.CompletedTask;
        });
    }

    /// <summary>Publishes the state of <paramref name="resource"/>. The ready event and the watcher run concurrently, so both take the lock.</summary>
    private sealed class Follower(ResourceNotificationService notifications, IResource resource, IResource local, IResource? container)
    {
        private readonly SemaphoreSlim _lock = new(1);
        private readonly HashSet<IResource> _failed = [];
        private bool _ready;

        internal Task ReadyAsync() => LockedAsync(() =>
        {
            _ready = true;
            return _failed.Count == 0 ? KnownResourceStates.Running : null;
        });

        internal async Task WatchAsync(CancellationToken stopping)
        {
            try
            {
                var running = false;
                await foreach (var update in notifications.WatchAsync(stopping).ConfigureAwait(false))
                {
                    if (update.Resource != local && update.Resource != container) continue;
                    var state = update.Snapshot.State?.Text;
                    var stopped = state == KnownResourceStates.FailedToStart || state == KnownResourceStates.Exited || state == KnownResourceStates.Finished;
                    if (stopped || state == KnownResourceStates.RuntimeUnhealthy)
                        await LockedAsync(() =>
                        {
                            // A stopped container gets a new ready event when it starts again; an unhealthy runtime doesn't cause one.
                            if (stopped) _ready = false;
                            // Only on the transition, not for every update while the container stays failed.
                            return _failed.Add(update.Resource) ? KnownResourceStates.FailedToStart : null;
                        }).ConfigureAwait(false);
                    else if (state == KnownResourceStates.Running)
                        await LockedAsync(() =>
                            _failed.Remove(update.Resource) && _failed.Count == 0 && _ready ? KnownResourceStates.Running : null).ConfigureAwait(false);

                    if (update.Resource != local) continue;
                    if (state == KnownResourceStates.Running && !running) _ = Task.Run(() => WatchReadyHandlersAsync(stopping), CancellationToken.None);
                    running = state == KnownResourceStates.Running;
                }
            }
            catch (OperationCanceledException) { }
        }

        /// <summary>A ready handler that throws ends the event before <see cref="ReadyAsync"/>. Waiting for the container is how to see that.</summary>
        private async Task WatchReadyHandlersAsync(CancellationToken stopping)
        {
            try
            {
                await notifications.WaitForResourceHealthyAsync(local.Name, WaitBehavior.WaitOnResourceUnavailable, stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
            catch (Exception)
            {
                // Aspire logged it. After a restart this can still be the previous run's error, which a finished ready event overrules.
                await LockedAsync(() => _ready ? null : KnownResourceStates.FailedToStart).ConfigureAwait(false);
            }
        }

        private async Task LockedAsync(Func<string?> next)
        {
            await _lock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (next() is { } state)
                    await notifications.PublishUpdateAsync(resource, s => s with
                    {
                        State = new ResourceStateSnapshot(state,
                            state == KnownResourceStates.Running ? KnownResourceStateStyles.Success : KnownResourceStateStyles.Error),
                    }).ConfigureAwait(false);
            }
            finally
            {
                _lock.Release();
            }
        }
    }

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
}
