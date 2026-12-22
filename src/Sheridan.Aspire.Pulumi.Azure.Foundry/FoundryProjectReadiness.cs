using System.ClientModel;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;

namespace Sheridan.Aspire.Pulumi.Azure.Foundry;

/// <summary>Retries data-plane calls while the endpoint of a new Foundry project isn't served yet.</summary>
internal static class FoundryProjectReadiness
{
    internal const int MaxRetryAttempts = 11;
    internal static readonly TimeSpan DefaultDelay = TimeSpan.FromSeconds(5);

    /// <summary>Whether a 404 is about the project's endpoint, not about the object that was asked for.</summary>
    internal static bool IsProjectEndpointNotReady(ClientResultException ex) =>
        ex.Status == 404 &&
        (ex.Message.Contains("Subdomain does not map to a resource", StringComparison.OrdinalIgnoreCase)
         || ex.Message.Contains("The project does not exist", StringComparison.OrdinalIgnoreCase));

    /// <summary>Creates the retry pipeline; <paramref name="what"/> names the deployment in the log.</summary>
    internal static ResiliencePipeline Create(string project, string what, ILogger logger, TimeSpan? delay = null)
    {
        var wait = delay ?? DefaultDelay;
        return new ResiliencePipelineBuilder().AddRetry(new RetryStrategyOptions
        {
            Delay = wait,
            MaxRetryAttempts = MaxRetryAttempts,
            ShouldHandle = new PredicateBuilder().Handle<ClientResultException>(IsProjectEndpointNotReady),
            OnRetry = retry =>
            {
                logger.LogWarning("Foundry project endpoint for '{Project}' is not ready yet. Retrying {What} deployment in {Seconds:n0} seconds ({Attempt}/{Max}).",
                    project, what, wait.TotalSeconds, retry.AttemptNumber + 1, MaxRetryAttempts);
                return ValueTask.CompletedTask;
            },
        }).Build();
    }
}
