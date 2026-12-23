using System.ClientModel.Primitives;
using System.Text.Json.Nodes;
using Aspire.Hosting.ApplicationModel;
using Azure.AI.Projects.Agents;
using Sheridan.Aspire.Pulumi.Azure.Foundry;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public sealed class FoundryToolboxTests
{
    private static FoundryToolboxResource NewToolbox() => new("tools", new FoundryProjectResource("proj", new FoundryResource("foundry")));

    [Fact]
    public void Tool_names_must_be_unique()
    {
        var toolbox = NewToolbox();
        toolbox.AddTool(new FoundryToolboxWebSearchToolDefinition("web", null));
        Assert.Throws<InvalidOperationException>(() => toolbox.AddTool(new FoundryToolboxWebSearchToolDefinition("web", "again")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Product manuals")]
    public void AI_search_tool_sends_its_name_and_description(string? description)
    {
        var tool = FoundryToolboxAISearchToolDefinition.Build("conn-id", "docs", "manuals", description);

        var json = JsonNode.Parse(ModelReaderWriter.Write<ProjectsAgentTool>(tool, ModelReaderWriterOptions.Json, AzureAIProjectsAgentsContext.Default).ToString())!;

        Assert.Equal("azure_ai_search", (string?)json["type"]);
        Assert.Equal("manuals", (string?)json["name"]);
        Assert.Equal(description, (string?)json["description"]);
        var index = json["azure_ai_search"]!["indexes"]![0]!;
        Assert.Equal("conn-id", (string?)index["project_connection_id"]);
        Assert.Equal("docs", (string?)index["index_name"]);
    }

    [Fact]
    public async Task Mcp_tool_resolves_to_an_mcp_definition_and_rejects_local_endpoints()
    {
        var ok = new FoundryToolboxMcpToolDefinition("docs", ReferenceExpression.Create($"https://example.com/mcp"), new FoundryToolboxMcpToolOptions { ServerLabel = "d" });
        Assert.NotNull(await ok.ResolveAsync(CancellationToken.None));

        var local = new FoundryToolboxMcpToolDefinition("docs", ReferenceExpression.Create($"https://localhost:5001/mcp"), null);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await local.ResolveAsync(CancellationToken.None));
    }
}
