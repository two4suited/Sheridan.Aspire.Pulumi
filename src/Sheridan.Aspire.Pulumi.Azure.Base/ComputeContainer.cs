using System.Globalization;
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
    /// An argument whose value is null is skipped.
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
                var source = arg switch
                {
                    IResourceBuilder<IResource> builder => builder.Resource,
                    bool b => b ? "true" : "false",
                    IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
                    _ => arg,
                };
                if (await resolve(source, timeout.Token) is { } value) resolved.Add(value);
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

    /// <summary>The http probes of a resource (<c>WithHttpProbe</c>) whose endpoint exists.</summary>
    public static IEnumerable<EndpointProbeAnnotation> EndpointProbes(IResource resource) =>
        resource.Annotations.OfType<EndpointProbeAnnotation>().Where(p => p.EndpointReference.Exists);

    /// <summary>An http probe in the shape Kubernetes and Container Apps share. TLS ends before the container, so it is always plain HTTP.</summary>
    public static Dictionary<string, object?> Probe(EndpointProbeAnnotation probe, int port) => new()
    {
        ["httpGet"] = new Dictionary<string, object?> { ["path"] = EscapeLiteral(probe.Path), ["port"] = port, ["scheme"] = "HTTP" },
        ["initialDelaySeconds"] = probe.InitialDelaySeconds,
        ["periodSeconds"] = probe.PeriodSeconds,
        ["timeoutSeconds"] = probe.TimeoutSeconds,
        ["successThreshold"] = probe.SuccessThreshold,
        ["failureThreshold"] = probe.FailureThreshold,
    };

    /// <summary>Whether Aspire sets the variable to tell an app which of its own endpoints to listen on.</summary>
    public static bool IsListenerSetting(string key) =>
        key is "HTTPS_PORTS" ||
        (key.StartsWith("Kestrel__Endpoints__", StringComparison.OrdinalIgnoreCase) && key.EndsWith("__Url", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Throws <see cref="PulumiUnmappedEndpointException"/> when a value reads the address of an endpoint that has none. Aspire allocates
    /// addresses in run mode only, so waiting for one while publishing never ends.
    /// </summary>
    public static void ThrowIfUnmapped(object? value)
    {
        if (UnallocatedEndpoint(value) is { } endpoint)
            throw new PulumiUnmappedEndpointException(endpoint.Resource.Name, endpoint.EndpointName);
    }

    private static EndpointReference? UnallocatedEndpoint(object? value) => value switch
    {
        EndpointReference e => e.Exists && e.EndpointAnnotation.AllocatedEndpoint is null ? e : null,
        // These are read from the endpoint's definition.
        EndpointReferenceExpression { Property: EndpointProperty.Scheme or EndpointProperty.TlsEnabled } => null,
        EndpointReferenceExpression { Property: EndpointProperty.TargetPort, Endpoint.TargetPort: not null } => null,
        EndpointReferenceExpression e => UnallocatedEndpoint(e.Endpoint),
        // Before IResourceWithConnectionString: a connection string parameter is both, and its expression is itself.
        ParameterResource => null,
        ConnectionStringReference c => UnallocatedEndpoint(c.Resource),
        IResourceWithConnectionString r => UnallocatedEndpoint(r.ConnectionStringExpression),
        ReferenceExpression { IsConditional: true } e => UnallocatedEndpoint(e.Condition) ?? UnallocatedEndpoint(e.WhenTrue) ?? UnallocatedEndpoint(e.WhenFalse),
        ReferenceExpression e => e.ValueProviders.Select(UnallocatedEndpoint).FirstOrDefault(x => x is not null),
        _ => null,
    };

    /// <summary>Whether <see cref="Format"/> can apply a <see cref="ReferenceExpression"/> format specifier (<c>{value:uri}</c>).</summary>
    public static bool CanFormat(string? format) => format is null || string.Equals(format, "uri", StringComparison.OrdinalIgnoreCase);

    /// <summary>Applies a format specifier accepted by <see cref="CanFormat"/>, as Aspire does when it resolves the expression itself.</summary>
    public static string? Format(string? value, string? format) => value is null || format is null ? value : Uri.EscapeDataString(value);

    /// <summary>Escapes literal text for a Pulumi YAML string (<c>${</c> would start an interpolation).</summary>
    public static string EscapeLiteral(string value) => value.Replace("${", "$${");
}
