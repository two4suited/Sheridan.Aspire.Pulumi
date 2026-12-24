using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>A resource that can take an existing Azure resource (<c>AsExisting</c> / <c>PublishAsExisting</c>).</summary>
public interface IPulumiExistingResource : IPulumiAzureResource
{
    /// <summary>
    /// Records the existing resource. Each value is a literal, or the <c>${key}</c> expression of a parameter
    /// (<see cref="PulumiExistingParameters.UseExistingParameter"/>).
    /// </summary>
    void SetExisting(string name, string? resourceGroupName);
}

/// <summary>A resource whose connection string follows from its name, so <c>aspire run</c> can use a deployed one (<c>RunAsExisting</c>).</summary>
public interface IPulumiRunAsExistingResource : IPulumiAzureResource, IResourceWithConnectionString
{
    /// <summary>The DNS domain of the service in the Azure public cloud, e.g. <c>vault.azure.net</c>.</summary>
    string RunAsExistingDomain { get; }

    /// <summary>Why <c>RunAsExisting</c> can't be used with the resource as configured; null when it can.</summary>
    string? RunAsExistingConflict => null;

    /// <summary>The host name given to <c>RunAsExisting</c>; null outside run mode or without it.</summary>
    ReferenceExpression? RunAsExistingHost { get; set; }
}

/// <summary>Parameters that name an existing resource or its resource group.</summary>
public static class PulumiExistingParameters
{
    private sealed class Annotation(ParameterResource parameter) : IResourceAnnotation
    {
        public ParameterResource Parameter { get; } = parameter;
    }

    /// <summary>
    /// Returns the <c>${key}</c> expression to use where <paramref name="parameter"/> names something of
    /// <paramref name="resource"/>; the config entry is declared when the program is generated.
    /// </summary>
    public static string UseExistingParameter(this IResource resource, ParameterResource parameter)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(parameter);
        resource.Annotations.Add(new Annotation(parameter));
        return $"${{{PulumiAzureProgramExtensions.ToPulumiId(parameter.Name)}}}";
    }

    internal static IEnumerable<ParameterResource> ExistingParameters(this IResource resource) =>
        resource.Annotations.OfType<Annotation>().Select(a => a.Parameter).Distinct();
}

/// <summary>
/// Publishes the dashboard state of a <c>RunAsExisting</c> resource and its children, so that <c>WaitFor</c> on them completes.
/// </summary>
internal static class RunAsExistingInitializer
{
    internal static void Register(IDistributedApplicationBuilder builder, IPulumiRunAsExistingResource resource) =>
        builder.Eventing.Subscribe<InitializeResourceEvent>(resource, (@event, ct) =>
        {
            var model = @event.Services.GetRequiredService<DistributedApplicationModel>();
            var related = model.Resources.Where(r => Root(r) == resource).Prepend(resource).Distinct().ToList();
            // In the background: a parameter without a value waits for the user to enter it.
            _ = Task.Run(async () =>
            {
                var state = KnownResourceStates.Running;
                try
                {
                    await resource.ConnectionStringExpression.GetValueAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    @event.Logger.LogError(ex, "The connection string of '{Resource}' could not be resolved.", resource.Name);
                    state = KnownResourceStates.FailedToStart;
                }
                foreach (var r in related)
                    await @event.Notifications.PublishUpdateAsync(r, s => s with { State = state }).ConfigureAwait(false);
            }, ct);
            return Task.CompletedTask;
        });

    private static IResource Root(IResource resource) =>
        resource is IResourceWithParent child ? Root(child.Parent) : resource;
}
