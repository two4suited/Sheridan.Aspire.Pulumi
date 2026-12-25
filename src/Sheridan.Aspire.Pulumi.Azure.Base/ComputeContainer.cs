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
                timeout.CancelAfter(PulumiDeferral.ValueTimeout);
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
                logger.Log(stack?.Previewing == true ? LogLevel.Warning : LogLevel.Debug,
                    "Deferring the command-line arguments of {Resource}: {Message}", resource.Name, e.Message);
                return null;
            }
        }
        return resolved.Count > 0 ? resolved : null;
    }

    /// <summary>The http probes of a resource (<c>WithHttpProbe</c>) whose endpoint exists.</summary>
    public static IEnumerable<EndpointProbeAnnotation> EndpointProbes(IResource resource) =>
        resource.Annotations.OfType<EndpointProbeAnnotation>().Where(p => p.EndpointReference.Exists);

    /// <summary>
    /// The port and scheme to probe. A project serves plain HTTP on one port here (<c>HTTP_PORTS</c>; it isn't told to bind HTTPS), so
    /// that is the port to probe even through its https endpoint, which Aspire prefers when the probe names none. Another container
    /// listens on the endpoint's own port, with TLS when the endpoint is https and the environment doesn't end TLS in front of it.
    /// </summary>
    public static (int Port, bool Tls) ProbeTarget(
        IResource resource, EndpointAnnotation endpoint, Func<EndpointAnnotation, int> portOf, int httpPort, bool tlsEndsBefore)
    {
        var port = portOf(endpoint);
        if (endpoint.UriScheme != "https") return (port, false);
        if (resource.Annotations.OfType<IProjectMetadata>().Any()) return (httpPort, false);
        var servesHttp = resource.TryGetEndpoints(out var endpoints) && endpoints.Any(e => e.UriScheme == "http" && portOf(e) == port);
        return (port, Tls: !servesHttp && !(tlsEndsBefore && port == httpPort));
    }

    /// <summary>
    /// The <c>HTTP_PORTS</c> of an app, which Aspire can't resolve at publish time: <paramref name="httpPort"/>, which the environment
    /// sends traffic to, and the port of every other http endpoint, as upstream.
    /// </summary>
    public static string HttpPorts(IResource resource, int httpPort, Func<EndpointAnnotation, int> portOf) =>
        string.Join(';', (resource.TryGetEndpoints(out var endpoints) ? endpoints : []).Where(e => e.UriScheme == "http")
            .Select(portOf).Prepend(httpPort).Distinct().Select(p => p.ToString(CultureInfo.InvariantCulture)));

    /// <summary>An http probe in the shape Kubernetes and Container Apps share.</summary>
    public static Dictionary<string, object?> Probe(EndpointProbeAnnotation probe, (int Port, bool Tls) target) => new()
    {
        ["httpGet"] = new Dictionary<string, object?> { ["path"] = EscapeLiteral(probe.Path), ["port"] = target.Port, ["scheme"] = target.Tls ? "HTTPS" : "HTTP" },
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
    public static async Task ThrowIfUnmappedAsync(object? value, CancellationToken cancellationToken)
    {
        if (await UnallocatedEndpointAsync(value, cancellationToken) is { } endpoint)
            throw new PulumiUnmappedEndpointException(endpoint.Resource.Name, endpoint.EndpointName);
    }

    private static async Task<EndpointReference?> UnallocatedEndpointAsync(object? value, CancellationToken cancellationToken)
    {
        switch (value)
        {
            case EndpointReference e:
                return e.Exists && e.EndpointAnnotation.AllocatedEndpoint is null ? e : null;
            // These are read from the endpoint's definition.
            case EndpointReferenceExpression { Property: EndpointProperty.Scheme or EndpointProperty.TlsEnabled }:
            case EndpointReferenceExpression { Property: EndpointProperty.TargetPort, Endpoint.TargetPort: not null }:
                return null;
            case EndpointReferenceExpression e:
                return await UnallocatedEndpointAsync(e.Endpoint, cancellationToken);
            // Before IResourceWithConnectionString: a connection string parameter is both, and its expression is itself.
            case ParameterResource:
                return null;
            case ConnectionStringReference c:
                return await UnallocatedEndpointAsync(c.Resource, cancellationToken);
            case IResourceWithConnectionString r:
                return await UnallocatedEndpointAsync(r.ConnectionStringExpression, cancellationToken);
            case ReferenceExpression { IsConditional: true } e:
                // Only the branch that is used matters.
                if (await UnallocatedEndpointAsync(e.Condition, cancellationToken) is { } inCondition) return inCondition;
                var condition = await e.Condition!.GetValueAsync(cancellationToken);
                return await UnallocatedEndpointAsync(
                    string.Equals(condition, e.MatchValue, StringComparison.OrdinalIgnoreCase) ? e.WhenTrue : e.WhenFalse, cancellationToken);
            case ReferenceExpression e:
                foreach (var provider in e.ValueProviders)
                    if (await UnallocatedEndpointAsync(provider, cancellationToken) is { } nested) return nested;
                return null;
            // A provider of another library: it can only be judged by the endpoints it says it reads.
            case IValueWithReferences v:
                foreach (var reference in v.References.Where(r => r is EndpointReference or EndpointReferenceExpression))
                    if (await UnallocatedEndpointAsync(reference, cancellationToken) is { } referenced) return referenced;
                return null;
            default:
                return null;
        }
    }

    /// <summary>Whether <see cref="Format"/> can apply a <see cref="ReferenceExpression"/> format specifier (<c>{value:uri}</c>).</summary>
    public static bool CanFormat(string? format) => format is null || string.Equals(format, "uri", StringComparison.OrdinalIgnoreCase);

    /// <summary>Applies a format specifier accepted by <see cref="CanFormat"/>, as Aspire does when it resolves the expression itself.</summary>
    public static string? Format(string? value, string? format) => value is null || format is null ? value : Uri.EscapeDataString(value);

    /// <summary>
    /// Escapes literal text for a Pulumi YAML string, where <c>${</c> would start an interpolation and <c>$$</c> stands for one
    /// <c>$</c>: every <c>$</c> before a <c>{</c> or another <c>$</c> is doubled.
    /// </summary>
    public static string EscapeLiteral(string value) => System.Text.RegularExpressions.Regex.Replace(value, @"\$(?=[${])", "$$$$");
}
