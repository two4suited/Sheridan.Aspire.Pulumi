using System.Globalization;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>
/// Reads endpoints of deployed resources from outside their compute environment, after that environment has been deployed. Aspire allocates
/// addresses in run mode only, so waiting for one while deploying never ends; the environment that owns the resource knows its address.
/// </summary>
internal static class CrossEnvironmentEndpoints
{
    /// <summary>The compute environment a resource is deployed to, or null.</summary>
    public static IComputeEnvironmentResource? OwnerOf(IResource resource) =>
        resource.GetComputeEnvironment() ?? resource.GetDeploymentTargetAnnotation()?.ComputeEnvironment;

    /// <summary>The value of an endpoint property as the owning compute environment expresses it.</summary>
    /// <param name="expression">The endpoint property.</param>
    /// <param name="mustBeExternal">Whether to reject an app without external endpoints, because the reader can only use a public address.</param>
    public static ReferenceExpression GetExpression(EndpointReferenceExpression expression, bool mustBeExternal = false)
    {
        var endpoint = expression.Endpoint;
        var name = $"Endpoint '{endpoint.EndpointName}' of '{endpoint.Resource.Name}'";
        if (!endpoint.Exists) throw new InvalidOperationException($"{name} does not exist.");
        if (OwnerOf(endpoint.Resource) is not { } environment)
            throw new NotSupportedException($"{name} has no deployed address: '{endpoint.Resource.Name}' is not deployed to a compute environment.");
        // One external HTTP endpoint makes the app's ingress, which serves all of them, public.
        if (mustBeExternal && !endpoint.Resource.Annotations.OfType<EndpointAnnotation>().Any(e => e.IsExternal && (e.UriScheme is "http" or "https")))
            throw new InvalidOperationException(
                $"{name} is internal to compute environment '{environment.Name}', so it can't be reached from outside it. Call WithExternalHttpEndpoints() on '{endpoint.Resource.Name}'.");
        return environment.GetEndpointPropertyExpression(expression);
    }

    /// <summary>Resolves a value for a reader outside Azure's private networks, reading the endpoints in it (at any depth) from their compute environments.</summary>
    public static async Task<string?> ResolvePublicAsync(object? value, CancellationToken cancellationToken)
    {
        switch (value)
        {
            case EndpointReference endpoint:
                return await GetExpression(endpoint.Property(EndpointProperty.Url), mustBeExternal: true).GetValueAsync(cancellationToken);
            case EndpointReferenceExpression endpoint:
                return await GetExpression(endpoint, mustBeExternal: true).GetValueAsync(cancellationToken);
            case ConnectionStringReference reference when ReferencedResources(reference).Any():
                return await ResolvePublicAsync(reference.Resource.ConnectionStringExpression, cancellationToken);
            case IResourceWithConnectionString resource when ReferencedResources(resource).Any():
                return await ResolvePublicAsync(resource.ConnectionStringExpression, cancellationToken);
            case ReferenceExpression { IsConditional: true } conditional:
                var condition = await ResolvePublicAsync(conditional.Condition, cancellationToken);
                return await ResolvePublicAsync(
                    string.Equals(condition, conditional.MatchValue, StringComparison.OrdinalIgnoreCase) ? conditional.WhenTrue : conditional.WhenFalse, cancellationToken);
            case ReferenceExpression expression when expression.StringFormats.All(ComputeContainer.CanFormat):
                var args = new object?[expression.ValueProviders.Count];
                for (var i = 0; i < args.Length; i++)
                    args[i] = ComputeContainer.Format(await ResolvePublicAsync(expression.ValueProviders[i], cancellationToken), expression.StringFormats[i]);
                return string.Format(CultureInfo.InvariantCulture, expression.Format, args);
            case IValueProvider provider:
                await ComputeContainer.ThrowIfUnmappedAsync(provider, cancellationToken);
                return await provider.GetValueAsync(cancellationToken);
            default:
                return value?.ToString();
        }
    }

    /// <summary>The resources whose endpoints a value reads, at any depth.</summary>
    public static IEnumerable<IResource> ReferencedResources(object? value) => ReferencedEndpoints(value).Select(e => e.Endpoint.Resource);

    /// <summary>
    /// The endpoint properties a value reads, at any depth. A whole <see cref="EndpointReference"/> counts as its URL.
    /// Without <paramref name="branches"/>, those that only a branch of a conditional expression reads are left out, because
    /// only one of the branches is resolved.
    /// </summary>
    public static IEnumerable<EndpointReferenceExpression> ReferencedEndpoints(object? value, bool branches = true) => value switch
    {
        EndpointReference endpoint => [endpoint.Property(EndpointProperty.Url)],
        EndpointReferenceExpression endpoint => [endpoint],
        // Before IResourceWithConnectionString: a connection string parameter is both, and its expression is itself.
        ParameterResource => [],
        ConnectionStringReference reference => ReferencedEndpoints(reference.Resource, branches),
        IResourceWithConnectionString resource => ReferencedEndpoints(resource.ConnectionStringExpression, branches),
        ReferenceExpression { IsConditional: true } c => (branches ? new object?[] { c.Condition, c.WhenTrue, c.WhenFalse } : [c.Condition])
            .SelectMany(v => ReferencedEndpoints(v, branches)),
        ReferenceExpression expression => expression.ValueProviders.SelectMany(v => ReferencedEndpoints(v, branches)),
        _ => [],
    };

    /// <summary>The pipeline steps after which the endpoints of a deployed resource can be read: those of its deployment target and of its environment's stack.</summary>
    public static IEnumerable<PipelineStep> DeploySteps(
        PipelineConfigurationContext context, IResource resource)
    {
        if (OwnerOf(resource) is not { } environment) return [];
        var steps = resource.GetDeploymentTargetAnnotation(environment)?.DeploymentTarget is { } target
            ? context.GetSteps(target, WellKnownPipelineTags.DeployCompute)
            : [];
        return environment is IPulumiProgramContributor contributor && context.Model.FindPulumiStack(contributor) is { } stack
            ? steps.Concat(context.GetSteps(stack, WellKnownPipelineTags.DeployCompute))
            : steps;
    }
}
