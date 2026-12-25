using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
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

    /// <summary>Forgets what an earlier <c>AsExisting</c> call recorded, so that the last call wins and no unused config entry is left.</summary>
    internal static void ResetExisting(this IResource resource)
    {
        foreach (var annotation in resource.Annotations.OfType<Annotation>().ToList()) resource.Annotations.Remove(annotation);
        if (resource is PulumiAzureResource azure) azure.ResetResourceGroupOfExisting();
    }

    internal static IEnumerable<ParameterResource> ExistingParameters(this IResource resource) =>
        resource.Annotations.OfType<Annotation>().Select(a => a.Parameter).Distinct();

    /// <summary>Declares the config entries that the <c>${key}</c> expressions of <see cref="UseExistingParameter"/> read.</summary>
    /// <remarks>
    /// The value of a parameter is the default of its entry, so a stack config value under the parameter's key wins. Not so
    /// for a secret parameter that has a value: it is passed as a secret value of its own, which such a config value does
    /// not override. A secret parameter without a value is read from the stack's config.
    /// </remarks>
    internal static async Task DeclareAsync(PulumiProgram program, PipelineStepContext context, IResource resource)
    {
        foreach (var parameter in resource.ExistingParameters())
        {
            var key = PulumiAzureProgramExtensions.ToPulumiId(parameter.Name);
            var value = await ReadAsync(parameter, resource.Name, context).ConfigureAwait(false);
            if (parameter.Secret && value is not null)
                // Kept out of Pulumi.yaml: passed as a secret config value, under a variable with the parameter's key.
                program.Variables[key] = program.AddSecretValue(key, value);
            else
            {
                program.ClaimConfigurationKey(key, parameter);
                var entry = new Dictionary<string, object?> { ["type"] = "string" };
                if (value is not null) entry["default"] = value;
                if (parameter.Secret) entry["secret"] = true;
                program.Configuration[key] = entry;
            }
        }
    }

    /// <summary>The value of a parameter of the resource <paramref name="owner"/>, or null when it has none and has to come from the stack's config.</summary>
    internal static async Task<string?> ReadAsync(ParameterResource parameter, string owner, PipelineStepContext context)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timeout.CancelAfter(PulumiDeferral.ValueTimeout);
        try
        {
            if (await parameter.GetValueAsync(timeout.Token).ConfigureAwait(false) is { Length: > 0 } value) return value;
        }
        catch (Exception e) when (e is not OperationCanceledException || !context.CancellationToken.IsCancellationRequested)
        {
            // No value: the caller declares the config entry.
        }
        context.Logger.LogInformation("Parameter '{Parameter}' of '{Resource}' has no value; Pulumi reads the config entry '{Key}' of the stack instead.",
            parameter.Name, owner, PulumiAzureProgramExtensions.ToPulumiId(parameter.Name));
        return null;
    }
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
