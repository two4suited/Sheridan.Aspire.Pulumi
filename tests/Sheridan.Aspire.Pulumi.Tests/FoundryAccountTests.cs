using System.ClientModel.Primitives;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Azure.AI.Extensions.OpenAI;
using Azure.AI.Projects.Agents;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.Foundry;
using Sheridan.Aspire.Pulumi.Azure.Search;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>The Foundry account's name, the capability host's roles and the options of AI Search tools.</summary>
public sealed class FoundryAccountTests
{
    private static async Task<string> PublishAsync(Action<IDistributedApplicationBuilder> model)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            model(builder);
        });
        return string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string Value(string yaml, string property) => Regex.Match(yaml, $@"\b{property}: (\S+)").Groups[1].Value;

    [Theory]
    [InlineData(null, "none")]
    [InlineData(null, "unique names")]
    [InlineData("chosen-subdomain", "property")]
    [InlineData("chosen-subdomain", "infrastructure")]
    public async Task The_account_is_named_like_its_subdomain_and_a_deployed_one_keeps_its_name(string? subDomain, string how)
    {
        var yaml = await PublishAsync(builder =>
        {
            if (how == "unique names") builder.CreateResourceBuilder(builder.Resources.OfType<PulumiStackResource>().Single()).WithUniqueNames("contoso");
            var foundry = builder.AddPulumiFoundry("foundry", builder.Rg("foundry"));
            if (how == "property") foundry.Resource.CustomSubDomainName = subDomain;
            if (how == "infrastructure") foundry.ConfigureInfrastructure(infra => infra.CognitiveServicesAccount.Set("properties.customSubDomainName", subDomain));
        });

        Assert.Equal(Value(yaml, "customSubDomainName"), Value(yaml, "accountName"));
        if (subDomain is not null) Assert.Equal(subDomain, Value(yaml, "accountName"));
        Assert.Contains("ignoreChanges: - accountName", yaml);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_chosen_account_name_is_applied_to_a_deployed_account_too(bool withAzureName)
    {
        var yaml = await PublishAsync(builder =>
        {
            var foundry = builder.AddPulumiFoundry("foundry", builder.Rg("foundry"));
            if (withAzureName) foundry.WithAzureName(AzureNameKind.CognitiveServicesAccount, "chosen");
            else foundry.ConfigureInfrastructure(infra => infra.CognitiveServicesAccount.Set("accountName", "chosen"));
        });

        Assert.Equal("chosen", Value(yaml, "accountName"));
        Assert.DoesNotContain("ignoreChanges", yaml);
    }

    [Fact]
    public async Task The_project_capability_host_waits_for_the_Cosmos_DB_Operator_role_of_the_project()
    {
        var yaml = await PublishAsync(builder =>
        {
            var project = builder.AddPulumiFoundry("foundry", builder.Rg("foundry")).AddProject("project");
            project.AddCapabilityHost("host")
                .WithCosmosDB(builder.AddPulumiCosmosDB("cosmos", builder.Rg("cosmos")))
                .WithStorage(builder.AddPulumiStorage("storage", builder.Rg("storage")))
                .WithSearch(builder.AddPulumiSearch("search", builder.Rg("search")));
        });

        var role = Regex.Match(yaml, @"foundryprojectcosmosCosmosDBOperator: type: .{0,400}").Value;
        Assert.Contains("principalId: ${foundryproject.identity.principalId}", role);
        Assert.Contains("230815da-be43-4aae-9cb4-875f7bd000aa", role);
        Assert.Contains("scope: ${cosmos.id}", role);
        var host = yaml[yaml.IndexOf("ProjectCapabilityHost", StringComparison.Ordinal)..];
        Assert.Contains("CosmosDBOperator}", host);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AI_search_tools_send_the_query_options_that_are_set(bool set)
    {
        var options = set ? new FoundryAISearchToolOptions { QueryType = AzureAISearchQueryKind.Simple, TopK = 3, Filter = "kind eq 'manual'" } : new();

        var tool = FoundryToolboxAISearchToolDefinition.Build("conn-id", "docs", "manuals", null, options);

        var json = JsonNode.Parse(ModelReaderWriter.Write<ToolboxTool>(tool, ModelReaderWriterOptions.Json, AzureAIProjectsAgentsContext.Default).ToString())!;
        var index = json["azure_ai_search"]!["indexes"]![0]!;
        Assert.Equal(set ? "simple" : null, (string?)index["query_type"]);
        Assert.Equal(set ? 3 : null, (int?)index["top_k"]);
        Assert.Equal(set ? "kind eq 'manual'" : null, (string?)index["filter"]);
    }

    [Fact]
    public async Task An_ignored_change_set_on_the_account_stays()
    {
        var yaml = await PublishAsync(builder => builder.AddPulumiFoundry("foundry", builder.Rg("foundry"))
            .ConfigureInfrastructure(infra => infra.CognitiveServicesAccount.SetOption("ignoreChanges", new List<object?> { "tags" })));

        Assert.Contains("ignoreChanges: - tags - accountName", yaml);
    }

    [Fact]
    public void Toolboxes_get_the_search_options_too()
    {
        var app = DistributedApplication.CreateBuilder();
        var search = app.AddPulumiSearch("search", app.Rg("search"));
        var toolbox = app.AddPulumiFoundry("foundry", app.Rg("foundry")).AddProject("proj").AddToolbox("box")
            .WithAISearchTool("s", search, "docs", null, new() { TopK = 3 });

        var tool = Assert.IsType<FoundryToolboxAISearchToolDefinition>(Assert.Single(toolbox.Resource.Tools));
        Assert.Equal(3, tool.SearchOptions.TopK);
    }

    [Fact]
    public void AI_search_tools_keep_their_own_copy_of_the_options()
    {
        var app = DistributedApplication.CreateBuilder();
        var project = app.AddPulumiFoundry("foundry", app.Rg("foundry")).AddProject("proj");
        var options = new FoundryAISearchToolOptions { QueryType = AzureAISearchQueryKind.Simple };

        var tool = project.AddAISearchTool("s", "docs", options).Resource;
        options.QueryType = AzureAISearchQueryKind.Vector;

        Assert.Equal(AzureAISearchQueryKind.Simple, tool.SearchOptions.QueryType);
    }
}
