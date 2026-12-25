using Aspire.Hosting.ApplicationModel;
using Azure.AI.Extensions.OpenAI;
using Azure.AI.Projects.Agents;
using Sheridan.Aspire.Pulumi.Azure.Search;
using OpenAI.Responses;

namespace Sheridan.Aspire.Pulumi.Azure.Foundry;

/// <summary>A tool that can be attached to a Foundry prompt agent (mirrors the official <c>IFoundryTool</c>).</summary>
public interface IFoundryTool
{
    /// <summary>Builds the agent tool definition; called when the agent is deployed, so stack outputs are available.</summary>
    Task<ResponseTool> ToAgentToolAsync(CancellationToken cancellationToken = default);
}

/// <summary>Base class of the tool resources a <see cref="FoundryProjectResource"/> offers to its prompt agents.</summary>
public abstract class FoundryToolResource(string name, FoundryProjectResource project)
    : Resource(name), IFoundryTool, IResourceWithParent<FoundryProjectResource>
{
    public FoundryProjectResource Project { get; } = project ?? throw new ArgumentNullException(nameof(project));

    FoundryProjectResource IResourceWithParent<FoundryProjectResource>.Parent => Project;

    public abstract Task<ResponseTool> ToAgentToolAsync(CancellationToken cancellationToken = default);
}

public sealed class CodeInterpreterToolResource(string name, FoundryProjectResource project) : FoundryToolResource(name, project)
{
    public override Task<ResponseTool> ToAgentToolAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<ResponseTool>(new CodeInterpreterTool(new CodeInterpreterToolContainer(new AutomaticCodeInterpreterToolContainerConfiguration())));
}

public sealed class FileSearchToolResource(string name, FoundryProjectResource project) : FoundryToolResource(name, project)
{
    public IList<string> VectorStoreIds { get; init; } = [];

    public override Task<ResponseTool> ToAgentToolAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<ResponseTool>(ResponseTool.CreateFileSearchTool(VectorStoreIds, null, null, null));
}

public sealed class WebSearchToolResource(string name, FoundryProjectResource project) : FoundryToolResource(name, project)
{
    public override Task<ResponseTool> ToAgentToolAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<ResponseTool>(ResponseTool.CreateWebSearchTool(null, null, null));
}

public sealed class ImageGenerationToolResource(string name, FoundryProjectResource project) : FoundryToolResource(name, project)
{
    public override Task<ResponseTool> ToAgentToolAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<ResponseTool>(new ImageGenerationTool());
}

public sealed class ComputerToolResource(string name, FoundryProjectResource project, int displayWidth = 1024, int displayHeight = 768, string environment = "browser")
    : FoundryToolResource(name, project)
{
    public int DisplayWidth { get; } = displayWidth;
    public int DisplayHeight { get; } = displayHeight;
    public string Environment { get; } = environment;

    public override Task<ResponseTool> ToAgentToolAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<ResponseTool>(new ComputerTool(new ComputerToolEnvironment(Environment), DisplayWidth, DisplayHeight));
}

/// <summary>How an Azure AI Search tool queries its index. What is left null is left to the service.</summary>
public sealed class FoundryAISearchToolOptions
{
    /// <summary>
    /// The kind of query. The service's default, <c>vector_semantic_hybrid</c>, needs an index with a vectorizer and a semantic
    /// configuration; use <c>AzureAISearchQueryKind.Simple</c> for a plain text index.
    /// </summary>
    public AzureAISearchQueryKind? QueryType { get; set; }

    /// <summary>How many documents a query returns.</summary>
    public int? TopK { get; set; }

    /// <summary>An OData filter applied to each query.</summary>
    public string? Filter { get; set; }

    internal AzureAISearchToolIndex ToIndex(string connectionId, string? indexName)
    {
        var index = new AzureAISearchToolIndex { ProjectConnectionId = connectionId, IndexName = indexName };
        if (QueryType is { } queryType) index.QueryType = queryType;
        if (TopK is { } topK) index.TopK = topK;
        if (Filter is { } filter) index.Filter = filter;
        return index;
    }

    internal FoundryAISearchToolOptions Copy() => (FoundryAISearchToolOptions)MemberwiseClone();
}

/// <summary>An Azure AI Search tool; the search resource is linked with <c>WithReference(search)</c>, which adds the project connection.</summary>
public sealed class AzureAISearchToolResource(string name, FoundryProjectResource project) : FoundryToolResource(name, project)
{
    public AzureSearchResource? SearchResource { get; internal set; }
    public string? IndexName { get; set; }

    /// <summary>The query type, number of results and filter.</summary>
    public FoundryAISearchToolOptions SearchOptions { get; internal set; } = new();

    internal FoundryProjectConnectionResource? Connection { get; set; }

    public override async Task<ResponseTool> ToAgentToolAsync(CancellationToken cancellationToken = default)
    {
        var connection = Connection ?? throw new InvalidOperationException(
            $"Azure AI Search tool '{Name}' does not have a backing resource configured. Call .WithReference(searchResource) to link it to an Azure AI Search resource.");
        var id = await connection.IdOutput.GetValueAsync(cancellationToken);
        if (string.IsNullOrEmpty(id))
            throw new InvalidOperationException($"Failed to resolve connection ID for Azure AI Search tool '{Name}'. The Foundry project connection may not have been provisioned correctly.");
        var options = new AzureAISearchToolOptions([SearchOptions.ToIndex(id, IndexName)]);
        return new AzureAISearchTool(options);
    }
}

/// <summary>A Bing grounding tool; the connection is linked with <c>WithReference(connection)</c>.</summary>
public sealed class BingGroundingToolResource(string name, FoundryProjectResource project) : FoundryToolResource(name, project)
{
    internal FoundryProjectConnectionResource? Connection { get; set; }

    public override async Task<ResponseTool> ToAgentToolAsync(CancellationToken cancellationToken = default)
    {
        var connection = Connection ?? throw new InvalidOperationException(
            $"Bing Grounding tool '{Name}' does not have a project connection. Call .WithReference(connection) with AddBingGroundingConnection().");
        var id = await connection.IdOutput.GetValueAsync(cancellationToken);
        if (string.IsNullOrEmpty(id))
            throw new InvalidOperationException($"Failed to resolve connection ID for Bing Grounding tool '{Name}'. The Foundry project connection may not have been provisioned correctly.");
        var options = new BingGroundingSearchToolOptions([new BingGroundingSearchOptions(id)]);
        return new BingGroundingTool(options);
    }
}

public sealed class SharePointToolResource(string name, FoundryProjectResource project, params string[] projectConnectionIds) : FoundryToolResource(name, project)
{
    public IList<string> ProjectConnectionIds { get; } = projectConnectionIds.ToList();

    public override Task<ResponseTool> ToAgentToolAsync(CancellationToken cancellationToken = default)
    {
        var options = new SharePointGroundingToolOptions();
        foreach (var id in ProjectConnectionIds) options.ProjectConnections.Add(new ToolProjectConnection(id));
        return Task.FromResult<ResponseTool>(new SharePointPreviewTool(options));
    }
}

public sealed class FabricToolResource(string name, FoundryProjectResource project, params string[] projectConnectionIds) : FoundryToolResource(name, project)
{
    public IList<string> ProjectConnectionIds { get; } = projectConnectionIds.ToList();

    public override Task<ResponseTool> ToAgentToolAsync(CancellationToken cancellationToken = default)
    {
        var options = new FabricDataAgentToolOptions();
        foreach (var id in ProjectConnectionIds) options.ProjectConnections.Add(new ToolProjectConnection(id));
        return Task.FromResult<ResponseTool>(new MicrosoftFabricPreviewTool(options));
    }
}

public sealed class FunctionToolResource(string name, FoundryProjectResource project, string functionName, BinaryData parameters, string? description = null, bool? strictModeEnabled = null)
    : FoundryToolResource(name, project)
{
    public string FunctionName { get; } = functionName;
    public BinaryData Parameters { get; } = parameters;
    public string? Description { get; } = description;
    public bool? StrictModeEnabled { get; } = strictModeEnabled;

    public override Task<ResponseTool> ToAgentToolAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<ResponseTool>(ResponseTool.CreateFunctionTool(FunctionName, Parameters, StrictModeEnabled, Description));
}

public sealed class AzureFunctionToolResource : FoundryToolResource
{
    public AzureFunctionToolResource(string name, FoundryProjectResource project, string functionName, string description, BinaryData parameters,
        string inputQueueEndpoint, string inputQueueName, string outputQueueEndpoint, string outputQueueName) : base(name, project)
    {
        ArgumentException.ThrowIfNullOrEmpty(functionName);
        ArgumentException.ThrowIfNullOrEmpty(description);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentException.ThrowIfNullOrEmpty(inputQueueEndpoint);
        ArgumentException.ThrowIfNullOrEmpty(inputQueueName);
        ArgumentException.ThrowIfNullOrEmpty(outputQueueEndpoint);
        ArgumentException.ThrowIfNullOrEmpty(outputQueueName);

        FunctionName = functionName;
        Description = description;
        Parameters = parameters;
        InputQueueEndpoint = inputQueueEndpoint;
        InputQueueName = inputQueueName;
        OutputQueueEndpoint = outputQueueEndpoint;
        OutputQueueName = outputQueueName;
    }

    public string FunctionName { get; }
    public string Description { get; }
    public BinaryData Parameters { get; }
    public string InputQueueEndpoint { get; }
    public string InputQueueName { get; }
    public string OutputQueueEndpoint { get; }
    public string OutputQueueName { get; }

    public override Task<ResponseTool> ToAgentToolAsync(CancellationToken cancellationToken = default)
    {
        var function = new AzureFunctionDefinitionFunction(FunctionName, Parameters) { Description = Description };
        var definition = new AzureFunctionDefinition(function,
            new AzureFunctionBinding(new AzureFunctionStorageQueue(InputQueueEndpoint, InputQueueName)),
            new AzureFunctionBinding(new AzureFunctionStorageQueue(OutputQueueEndpoint, OutputQueueName)));
        return Task.FromResult<ResponseTool>(new AzureFunctionTool(definition));
    }
}
