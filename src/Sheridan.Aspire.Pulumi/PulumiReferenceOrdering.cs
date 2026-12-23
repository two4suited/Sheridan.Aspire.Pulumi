using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Sheridan.Aspire.Pulumi;

/// <summary>
/// Turns Aspire's resource relationships into pipeline ordering between Pulumi stacks. A resource hosted in stack S that
/// consumes another resource (WithReference, an endpoint/connection-string/<see cref="PulumiOutputReference"/> in its
/// environment, or an explicit WaitFor) implicitly waits for the stack hosting that resource: S's provision step is made
/// to depend on the other stack's deploy step, so the outputs S reads exist (and S's program, regenerated after its own
/// provision pass, resolves them). Within one stack the provision-then-deploy split already provides the ordering.
/// </summary>
internal static class PulumiReferenceOrdering
{
    public static void Configure(PipelineConfigurationContext context, PulumiStackResource stack)
    {
        var stacks = context.Model.Resources.OfType<PulumiStackResource>().ToList();
        if (stacks.Count < 2) return;

        var dependencies = Dependencies(context.Model, context.Services.GetService<DistributedApplicationExecutionContext>(), stack, stacks);
        foreach (var dependency in dependencies)
        {
            OrderDestroy(context, stack, dependency);
            var provisionSteps = context.GetSteps(stack, WellKnownPipelineTags.ProvisionInfrastructure).ToList();
            foreach (var producer in context.GetSteps(dependency, WellKnownPipelineTags.DeployCompute))
            foreach (var consumerStep in provisionSteps)
            {
                if (WouldCreateCycle(context.Steps, consumerStep, producer))
                    throw new InvalidOperationException(
                        $"Pulumi stacks '{stack.Name}' and '{dependency.Name}' reference each other's resources, which creates a circular deployment dependency.");
                if (!consumerStep.DependsOnSteps.Contains(producer.Name)) consumerStep.DependsOn(producer);
            }
        }
    }

    /// <summary>The stacks that <paramref name="stack"/> depends on and those that depend on it, and the ones it is deployed after.</summary>
    internal static (List<PulumiStackResource> Linked, HashSet<PulumiStackResource> DeployedBefore) LinkedStacks(DistributedApplicationModel model,
        DistributedApplicationExecutionContext executionContext, PulumiStackResource stack)
    {
        var stacks = model.Resources.OfType<PulumiStackResource>().ToList();
        if (stacks.Count < 2) return ([], []);
        var direct = stacks.ToDictionary(s => s, s => Dependencies(model, executionContext, s, stacks));
        var before = new HashSet<PulumiStackResource>();
        var pending = new Stack<PulumiStackResource>(direct[stack]);
        while (pending.TryPop(out var next))
            if (next != stack && before.Add(next)) foreach (var d in direct[next]) pending.Push(d);
        return ([.. stacks.Where(other => other != stack && (direct[stack].Contains(other) || direct[other].Contains(stack)))], before);
    }

    private static HashSet<PulumiStackResource> Dependencies(DistributedApplicationModel model, DistributedApplicationExecutionContext? executionContext,
        PulumiStackResource stack, List<PulumiStackResource> stacks)
    {
        var dependencies = new HashSet<PulumiStackResource>();

        foreach (var consumer in model.Resources)
        {
            if (consumer is PulumiStackResource || HostStack(consumer, stacks) != stack) continue;

            var references = new HashSet<IResource>();
            var outputStacks = new HashSet<PulumiStackResource>();

            foreach (var wait in consumer.Annotations.OfType<WaitAnnotation>()) references.Add(wait.Resource);
            foreach (var needs in consumer.Annotations.OfType<IPulumiStackDependencyAnnotation>()) references.Add(needs.Dependency);

            if (executionContext is not null)
            {
                try
                {
                    var envVars = new Dictionary<string, object>();
                    var envContext = new EnvironmentCallbackContext(executionContext, consumer, envVars, CancellationToken.None);
                    foreach (var a in consumer.Annotations.OfType<EnvironmentCallbackAnnotation>())
                        a.Callback(envContext).GetAwaiter().GetResult();
                    foreach (var value in envVars.Values) Collect(value, references, outputStacks);
                }
                catch (Exception)
                {
                    // Callbacks that need runtime values can't be evaluated this early; relationships expressed
                    // through WaitFor/WithReference annotations are still honoured below.
                }
            }

            foreach (var reference in references)
                if (reference != consumer && HostStack(reference, stacks) is { } other) dependencies.Add(other);
            foreach (var other in outputStacks) dependencies.Add(other);
        }

        foreach (var needs in stack.Annotations.OfType<IPulumiStackDependencyAnnotation>())
            if (needs.Dependency is PulumiStackResource explicitly) dependencies.Add(explicitly);
        dependencies.Remove(stack);
        return dependencies;
    }

    /// <summary>
    /// Destroys <paramref name="dependent"/> before <paramref name="dependency"/>, the reverse of the deploy order. Only for a
    /// whole <c>aspire destroy</c>: with a hard dependency, destroying one stack by its step would take the others with it.
    /// </summary>
    internal static void OrderDestroy(PipelineConfigurationContext context, PulumiStackResource dependent, PulumiStackResource dependency)
    {
        if (context.Services.GetService<IOptions<PipelineOptions>>()?.Value.Step != WellKnownPipelineSteps.Destroy) return;
        var first = context.Steps.FirstOrDefault(s => s.Name == $"pulumi-destroy-{dependent.Name}");
        var then = context.Steps.FirstOrDefault(s => s.Name == $"pulumi-destroy-{dependency.Name}");
        if (first is not null && then is not null && !then.DependsOnSteps.Contains(first.Name)) then.DependsOn(first);
    }

    /// <summary>The Pulumi stack a resource is provisioned or hosted in, or null when it isn't Pulumi-managed (or the stack is ambiguous).</summary>
    internal static PulumiStackResource? HostStack(IResource resource, IReadOnlyCollection<PulumiStackResource> stacks)
    {
        PulumiStackResource? Single() => stacks.Count == 1 ? stacks.First() : null;

        for (IResource? current = resource; current is not null; current = (current as IResourceWithParent)?.Parent)
        {
            // Where it runs first: a Functions project also contributes, to the stack of its host storage.
            if (current.Annotations.OfType<DeploymentTargetAnnotation>().FirstOrDefault()?.ComputeEnvironment is IPulumiProgramContributor env)
                return env.Stack ?? Single();
            if (current is IPulumiProgramContributor contributor) return contributor.Stack ?? Single();
        }
        return null;
    }

    private static void Collect(object? value, HashSet<IResource> found, HashSet<PulumiStackResource> outputStacks)
    {
        switch (value)
        {
            case PulumiOutputReference o: outputStacks.Add(o.Stack); break;
            case EndpointReference e: found.Add(e.Resource); break;
            case EndpointReferenceExpression ex: found.Add(ex.Endpoint.Resource); break;
            case ConnectionStringReference c: found.Add(c.Resource); break;
            case ReferenceExpression re:
                foreach (var p in re.ValueProviders) Collect(p, found, outputStacks);
                break;
            case IResource r: found.Add(r); break;
        }
    }

    private static bool WouldCreateCycle(IReadOnlyList<PipelineStep> steps, PipelineStep consumer, PipelineStep producer)
    {
        if (consumer.Name == producer.Name) return true;
        var byName = steps.ToDictionary(s => s.Name, StringComparer.Ordinal);
        var pending = new Stack<string>(producer.DependsOnSteps);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryPop(out var name))
        {
            if (!seen.Add(name)) continue;
            if (name == consumer.Name) return true;
            if (byName.TryGetValue(name, out var s)) foreach (var d in s.DependsOnSteps) pending.Push(d);
        }
        return false;
    }
}
