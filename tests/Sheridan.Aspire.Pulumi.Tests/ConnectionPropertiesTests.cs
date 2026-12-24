using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.CognitiveServices;
using Sheridan.Aspire.Pulumi.Azure.Foundry;
using Sheridan.Aspire.Pulumi.Azure.Search;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Issue #314: the connection properties the official integrations expose.</summary>
public class ConnectionPropertiesTests
{
    private static string Keys(IResourceBuilder<IResourceWithConnectionString> resource) =>
        string.Join(',', resource.Resource.GetConnectionProperties().Select(p => p.Key));

    [Fact]
    public void Search_OpenAI_and_Foundry_expose_the_upstream_properties()
    {
        var builder = DistributedApplication.CreateBuilder();
        var openai = builder.AddPulumiOpenAI("openai", builder.Rg("openai"));
        var foundry = builder.AddPulumiFoundry("foundry", builder.Rg("foundry"));

        Assert.Equal("Uri", Keys(builder.AddPulumiSearch("search", builder.Rg("search"))));
        Assert.Equal("Uri", Keys(openai));
        Assert.Equal("Uri,ModelName", Keys(openai.AddDeployment("chat", "gpt-4o", "2024-08-06")));
        Assert.Equal("Uri,AIInferenceUri", Keys(foundry));
        Assert.Equal("Uri,AIInferenceUri,ModelName,Format,Version", Keys(foundry.AddDeployment("model", "gpt-4o", "2024-08-06", "OpenAI")));
        Assert.Equal("Uri,ConnectionString,ApplicationInsightsConnectionString", Keys(foundry.AddProject("project")));
    }

    private static string Values(IResourceBuilder<IResourceWithConnectionString> resource) =>
        string.Join('\n', resource.Resource.GetConnectionProperties()
            // "{my-app.outputs.<name>}", with the name of the resource before it is bound to the stack.
            .Select(p => $"{p.Key}={System.Text.RegularExpressions.Regex.Replace(p.Value.ValueExpression, @"\{[\w-]+\.outputs\.", "{")}"));

    [Fact]
    public void Foundry_values()
    {
        var builder = DistributedApplication.CreateBuilder();
        var foundry = builder.AddPulumiFoundry("foundry", builder.Rg("foundry"));

        Assert.Equal(
            "Uri={foundryAiFoundryApiEndpoint}\nAIInferenceUri={foundryAiFoundryApiEndpoint}models\nModelName=model\nFormat=OpenAI\nVersion=2024-08-06",
            Values(foundry.AddDeployment("model", "gpt-4o", "2024-08-06", "OpenAI")));
    }

    [Fact]
    public void Foundry_Local_adds_the_key_and_names_the_local_model()
    {
        var builder = DistributedApplication.CreateBuilder();
        var foundry = builder.AddPulumiFoundry("foundry", builder.Rg("foundry")).RunAsFoundryLocal("http://localhost:5272/v1/");
        var model = foundry.AddDeployment("model", "phi-4", "1", "Microsoft").WithProperties(d => d.LocalModelId = "phi-4-local");

        Assert.Equal("Uri,AIInferenceUri,Key,ModelName,Format,Version", Keys(model));
        Assert.Contains("ModelName=phi-4-local", Values(model));
    }
}
