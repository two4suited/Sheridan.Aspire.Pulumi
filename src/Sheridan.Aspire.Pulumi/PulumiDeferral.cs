using Microsoft.Extensions.Logging;

namespace Sheridan.Aspire.Pulumi;

public static class PulumiDeferral
{
    /// <summary>How long resolving one environment value or argument may take. A secret output takes two CLI calls.</summary>
    public static readonly TimeSpan ValueTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Logs that an environment variable could not be resolved while generating the program and was left out. Before the
    /// stack's provision pass has run (the first generation of a deploy, or <c>aspire publish</c>, which has no real
    /// stack) that is expected and logged at debug level; the deploy pass regenerates the program once the
    /// infrastructure exists, and anything still unresolved then is worth a warning.
    /// </summary>
    public static void LogDeferredEnvironmentVariable(
        this ILogger logger, PulumiStackResource? stack, string key, string resource, Exception error)
    {
        var level = stack is { InfrastructureProvisioned: true } or { Previewing: true } ? LogLevel.Warning : LogLevel.Debug;
        logger.Log(level, "Deferring environment variable {Key} for {Resource}: {Message}", key, resource, error.Message);
    }

    /// <summary>
    /// Leaves an environment variable that could not be resolved out of the program. Before the stack's infrastructure is provisioned
    /// that is expected, because the deploy pass generates the program again. After that it fails the generation (see
    /// <see cref="PulumiProgram.Complete"/>), so that an app is not deployed without its settings, except for the two values that
    /// can't exist yet or at all, which are logged as a warning: an output that depends on an app of the stack that isn't deployed yet,
    /// and an endpoint the environment has no address for (<see cref="PulumiUnmappedEndpointException"/>).
    /// </summary>
    public static void DeferEnvironmentVariable(
        this PulumiProgram program, ILogger logger, PulumiStackResource? stack, string key, string resource, Exception error)
    {
        if (stack?.InfrastructureProvisioned != true || error is PulumiUnmappedEndpointException)
        {
            logger.LogDeferredEnvironmentVariable(stack, key, resource, error);
            return;
        }

        // Which outputs depend on an app is only known once every contributor has run.
        program.AddCheck(() =>
        {
            if (error is not PulumiOutputNotAvailableException { OutputName: { } output, StackName: { } outputStack }
                || outputStack != stack.Name || !program.OutputDependsOnApp(output))
                return $"environment variable '{key}' of '{resource}': {(error is OperationCanceledException ? $"reading its value took more than {ValueTimeout.TotalSeconds:0} seconds (is the Pulumi backend slow or unreachable?)" : error.Message)}";
            logger.LogDeferredEnvironmentVariable(stack, key, resource, error);
            return null;
        });
    }
}

/// <summary>A value reads the address of an endpoint that the compute environment of the app using it can't map to a deployed one.</summary>
public sealed class PulumiUnmappedEndpointException(string resource, string endpoint)
    : InvalidOperationException($"endpoint '{endpoint}' of '{resource}' has no address that can be used here (it is not deployed to the same compute environment, or the expression around it is not supported)");
