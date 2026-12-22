using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>Maps an endpoint property of a resource in a compute environment to its address there; false for an endpoint the environment doesn't deploy.</summary>
internal delegate bool TryGetEndpointValue(EndpointReferenceExpression endpoint, [NotNullWhen(true)] out string? value);

/// <summary>
/// Resolves environment values and arguments for a compute environment whose endpoint addresses are plain text (App Service, AKS).
/// Endpoints of the environment have no allocated address at publish time, so they are mapped with <paramref name="tryGetEndpoint"/>, at
/// any depth of an expression; everything else resolves through its value provider.
/// </summary>
internal sealed class ComputeValueResolver(TryGetEndpointValue tryGetEndpoint)
{
    public async Task<string?> ResolveAsync(object value, CancellationToken cancellationToken)
    {
        switch (value)
        {
            case string s:
                return s;
            case EndpointReference ep when tryGetEndpoint(ep.Property(EndpointProperty.Url), out var url):
                return url;
            case EndpointReferenceExpression epExpr when tryGetEndpoint(epExpr, out var endpointValue):
                return endpointValue;
            case ConnectionStringReference cs when ReadsMappedEndpoint(cs):
                return await ResolveAsync(cs.Resource.ConnectionStringExpression, cancellationToken);
            case IResourceWithConnectionString withConnectionString when ReadsMappedEndpoint(withConnectionString):
                return await ResolveAsync(withConnectionString.ConnectionStringExpression, cancellationToken);
            case ReferenceExpression { IsConditional: true } conditional when ReadsMappedEndpoint(conditional):
                var condition = await ResolveAsync(conditional.Condition!, cancellationToken);
                return await ResolveAsync(
                    string.Equals(condition, conditional.MatchValue, StringComparison.OrdinalIgnoreCase) ? conditional.WhenTrue! : conditional.WhenFalse!, cancellationToken);
            case ReferenceExpression { IsConditional: false } expr when ReadsMappedEndpoint(expr) && expr.StringFormats.All(ComputeContainer.CanFormat):
                var args = new object?[expr.ValueProviders.Count];
                for (var i = 0; i < args.Length; i++)
                    args[i] = ComputeContainer.Format(await ResolveAsync(expr.ValueProviders[i], cancellationToken), expr.StringFormats[i]);
                return string.Format(CultureInfo.InvariantCulture, expr.Format, args);
            case IValueProvider p:
                await ComputeContainer.ThrowIfUnmappedAsync(p, cancellationToken);
                return await p.GetValueAsync(cancellationToken);
            default:
                return value.ToString();
        }
    }

    /// <summary>Whether an expression (at any depth) reads an endpoint of the environment.</summary>
    private bool ReadsMappedEndpoint(object? value) => value switch
    {
        EndpointReference ep => tryGetEndpoint(ep.Property(EndpointProperty.Url), out _),
        EndpointReferenceExpression epExpr => tryGetEndpoint(epExpr, out _),
        // A connection string parameter's expression is itself.
        ParameterResource => false,
        ConnectionStringReference cs => ReadsMappedEndpoint(cs.Resource),
        IResourceWithConnectionString withConnectionString => ReadsMappedEndpoint(withConnectionString.ConnectionStringExpression),
        ReferenceExpression { IsConditional: true } c => ReadsMappedEndpoint(c.Condition) || ReadsMappedEndpoint(c.WhenTrue) || ReadsMappedEndpoint(c.WhenFalse),
        ReferenceExpression expr => expr.ValueProviders.Any(ReadsMappedEndpoint),
        _ => false,
    };
}
