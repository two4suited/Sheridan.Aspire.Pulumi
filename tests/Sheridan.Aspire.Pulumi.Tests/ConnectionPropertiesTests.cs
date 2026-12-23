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
        var openai = builder.AddPulumiOpenAI("openai");
        var foundry = builder.AddPulumiFoundry("foundry");

        Assert.Equal("Uri", Keys(builder.AddPulumiSearch("search")));
        Assert.Equal("Uri", Keys(openai));
        Assert.Equal("Uri,ModelName", Keys(openai.AddDeployment("chat", "gpt-4o", "2024-08-06")));
        Assert.Equal("Uri,AIInferenceUri", Keys(foundry));
        Assert.Equal("Uri,AIInferenceUri,ModelName,Format,Version", Keys(foundry.AddDeployment("model", "gpt-4o", "2024-08-06", "OpenAI")));
        Assert.Equal("Uri,ConnectionString,ApplicationInsightsConnectionString", Keys(foundry.AddProject("project")));
    }
}
