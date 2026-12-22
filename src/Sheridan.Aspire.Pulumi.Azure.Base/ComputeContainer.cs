using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Logging;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>What the compute environments (Container Apps, App Service, AKS) read from a compute resource to run its container.</summary>
internal static class ComputeContainer
{
    /// <summary>
    /// The image of a container that uses an existing one (<c>AddContainer("cache", "redis")</c>), or null when Aspire builds the
    /// image and pushes it to the environment's registry (projects and Dockerfile resources).
    /// </summary>
    public static string? PrebuiltImage(IResource resource) =>
        !resource.RequiresImageBuildAndPush() && resource.TryGetContainerImageName(out var image) ? image : null;

    /// <summary>The container's entrypoint (<c>WithEntrypoint</c>), or null to use the image's own.</summary>
    public static List<object?>? Entrypoint(IResource resource) =>
        resource is ContainerResource { Entrypoint: { Length: > 0 } entrypoint } ? [EscapeLiteral(entrypoint)] : null;

    /// <summary>
    /// The resource's command-line arguments (<c>WithArgs</c>), each turned into a program value by <paramref name="resolve"/>; null
    /// when there are none. An argument that reads an output of infrastructure that doesn't exist yet leaves all of them out until the
    /// provision pass has run, as with environment variables. After that it is an error: the rest would be a different command line.
    /// </summary>
    public static async Task<List<object?>?> ArgumentsAsync(
        IResource resource, DistributedApplicationExecutionContext executionContext, ILogger logger, PulumiStackResource? stack,
        Func<object, CancellationToken, Task<string?>> resolve, CancellationToken cancellationToken)
    {
        var args = new List<object>();
        foreach (var annotation in resource.Annotations.OfType<CommandLineArgsCallbackAnnotation>())
            await annotation.Callback(new CommandLineArgsCallbackContext(args, resource, cancellationToken) { ExecutionContext = executionContext, Logger = logger });

        var resolved = new List<object?>();
        foreach (var arg in args)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10)); // a secret output takes two CLI calls
                if (await resolve(arg is IResourceBuilder<IResource> builder ? builder.Resource : arg, timeout.Token) is { } value) resolved.Add(value);
            }
            catch (Exception e) when (e is not PulumiStackNotBoundException && (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
            {
                if (stack?.InfrastructureProvisioned == true)
                    throw new InvalidOperationException($"A command-line argument of '{resource.Name}' could not be resolved: {e.Message}", e);
                logger.LogDebug("Deferring the command-line arguments of {Resource}: {Message}", resource.Name, e.Message);
                return null;
            }
        }
        return resolved.Count > 0 ? resolved : null;
    }

    /// <summary>Escapes literal text for a Pulumi YAML string (<c>${</c> would start an interpolation).</summary>
    public static string EscapeLiteral(string value) => value.Replace("${", "$${");
}
