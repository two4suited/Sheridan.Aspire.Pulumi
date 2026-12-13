using System.Globalization;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Sheridan.Aspire.Pulumi.Azure.WebPubSub;

/// <summary>
/// Turns a handler's URL template into the string written to the program. Endpoints of apps have no address until they
/// are deployed, so they (and outputs of this stack) become Pulumi expressions; everything else is resolved as usual.
/// </summary>
internal sealed class EventHandlerUrlResolver(
    AzureWebPubSubHubResource hub, PulumiStackResource stack, PulumiProgram program, DistributedApplicationModel model,
    CancellationToken cancellationToken)
{
    public bool ReadsOwnOutput(object value) => Contains(value, v => v is PulumiOutputReference o && o.Stack == stack);

    private bool NeedsSubstitution(object value) =>
        Contains(value, v => v is EndpointReference or EndpointReferenceExpression || v is PulumiOutputReference o && o.Stack == stack);

    private static bool Contains(object? value, Func<object, bool> match) => value switch
    {
        null => false,
        _ when match(value) => true,
        ConnectionStringReference c => Contains(c.Resource.ConnectionStringExpression, match),
        IResourceWithConnectionString r => Contains(r.ConnectionStringExpression, match),
        ReferenceExpression { IsConditional: true } c => Contains(c.WhenTrue, match) || Contains(c.WhenFalse, match),
        ReferenceExpression e => e.ValueProviders.Any(p => Contains(p, match)),
        _ => false,
    };

    public async Task<string> ResolveAsync(object value)
    {
        switch (value)
        {
            case EndpointReference endpoint:
                return Endpoint(endpoint, EndpointProperty.Url);
            case EndpointReferenceExpression property:
                return Endpoint(property.Endpoint, property.Property);
            case PulumiOutputReference output when output.Stack == stack:
                return program.Outputs.TryGetValue(output.OutputName, out var declared) && declared is string expression
                    ? expression
                    : throw Error($"stack '{stack.Name}' declares no string output '{output.OutputName}'.");
            case ConnectionStringReference reference when NeedsSubstitution(reference):
                return await ResolveAsync(reference.Resource.ConnectionStringExpression).ConfigureAwait(false);
            case IResourceWithConnectionString resource when NeedsSubstitution(resource):
                return await ResolveAsync(resource.ConnectionStringExpression).ConfigureAwait(false);
            case ReferenceExpression { IsConditional: true } conditional when NeedsSubstitution(conditional):
                // The condition is compared now, so it can't be a value that only exists during deployment.
                if (NeedsSubstitution(conditional.Condition!))
                    throw Error("a condition can't depend on an endpoint or an output of the same stack.");
                var condition = await conditional.Condition!.GetValueAsync(cancellationToken).ConfigureAwait(false);
                return await ResolveAsync(string.Equals(condition, conditional.MatchValue, StringComparison.OrdinalIgnoreCase)
                    ? conditional.WhenTrue! : conditional.WhenFalse!).ConfigureAwait(false);
            case ReferenceExpression { IsConditional: false } composite when NeedsSubstitution(composite):
                if (composite.StringFormats.Any(f => f is not null))
                    throw Error("string formats can't be applied to values that are only known at deployment.");
                var args = new object?[composite.ValueProviders.Count];
                for (var i = 0; i < args.Length; i++)
                    args[i] = await ResolveAsync(composite.ValueProviders[i]).ConfigureAwait(false);
                return string.Format(CultureInfo.InvariantCulture, composite.Format, args);
            case IValueProvider provider:
                return await provider.GetValueAsync(cancellationToken).ConfigureAwait(false)
                    ?? throw Error("a referenced value is empty.");
            default:
                return value.ToString()!;
        }
    }

    private string Endpoint(EndpointReference endpoint, EndpointProperty property)
    {
        var app = endpoint.Resource;
        var environment = app.Annotations.OfType<DeploymentTargetAnnotation>().Select(a => a.ComputeEnvironment).FirstOrDefault(e => e is not null)
            ?? app.GetComputeEnvironment();
        if (environment is not IPulumiPublicEndpointEnvironment publicEnvironment)
            throw Error($"'{app.Name}' is not deployed to a Pulumi Azure Container Apps or App Service environment, so its endpoint has no public URL. Pass the URL, or a PulumiOutputReference (e.g. Front Door's GetEndpointUrl), instead.");
        if (environment is PulumiAzureResource { Stack: { } other } && other != stack)
            throw Error($"'{app.Name}' is in Pulumi stack '{other.Name}' but the hub's service is in '{stack.Name}'; they must share a stack for its endpoint to be referenced.");

        var host = publicEnvironment.GetPublicHostExpression(endpoint, model);
        return property switch
        {
            EndpointProperty.Url => $"https://{host}",
            EndpointProperty.Host or EndpointProperty.IPV4Host => host,
            EndpointProperty.Port => "443",
            EndpointProperty.HostAndPort => $"{host}:443",
            EndpointProperty.Scheme => "https",
            EndpointProperty.TlsEnabled => bool.TrueString,
            _ => throw Error($"endpoint property '{property}' is not available on a public URL."),
        };
    }

    private InvalidOperationException Error(string message) => new($"Event handler of hub '{hub.Name}': {message}");
}
