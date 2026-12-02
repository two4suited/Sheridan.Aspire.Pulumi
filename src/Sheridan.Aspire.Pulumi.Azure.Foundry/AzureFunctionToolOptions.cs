namespace Sheridan.Aspire.Pulumi.Azure.Foundry;

/// <summary>Defines an Azure Function tool and its Azure Storage queue bindings (mirrors Aspire.Hosting.Foundry's <c>AzureFunctionToolOptions</c>).</summary>
public sealed class AzureFunctionToolOptions
{
    /// <summary>The name of the Azure Function.</summary>
    public required string FunctionName { get; init; }

    /// <summary>The description the agent uses to decide when to call the function.</summary>
    public required string Description { get; init; }

    /// <summary>The JSON schema of the function parameters.</summary>
    public required string ParametersJson { get; init; }

    /// <summary>The Azure Storage Queue endpoint of the input binding.</summary>
    public required string InputQueueEndpoint { get; init; }

    /// <summary>The queue name of the input binding.</summary>
    public required string InputQueueName { get; init; }

    /// <summary>The Azure Storage Queue endpoint of the output binding.</summary>
    public required string OutputQueueEndpoint { get; init; }

    /// <summary>The queue name of the output binding.</summary>
    public required string OutputQueueName { get; init; }
}
