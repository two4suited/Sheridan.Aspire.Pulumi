using Aspire.Hosting;
using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public sealed class NspAccessRuleTests
{
    [Fact]
    public void Service_tags_are_emitted_on_the_access_rule()
    {
        var builder = DistributedApplication.CreateBuilder();
        var nsp = builder.AddPulumiNetworkSecurityPerimeter("nsp", builder.Rg("nsp"))
            .WithAccessRule(new AzureNspAccessRule
            {
                Name = "allow-monitor",
                Direction = NetworkSecurityPerimeterAccessRuleDirection.Inbound,
                ServiceTags = { AzureServiceTags.AzureMonitor }
            });

        nsp.WithPulumiStack(builder.AddPulumiStack("s", "dev"));
        var program = new PulumiProgram();
        var contribute = typeof(PulumiNetworkSecurityPerimeterResource).GetMethod("ContributeResourcesAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        ((Task)contribute.Invoke(nsp.Resource, [program, null, "rg", "westus"])!).GetAwaiter().GetResult();

        var rule = program.Resources.Values.OfType<Dictionary<string, object?>>()
            .Single(r => (string?)r["type"] == "azure-native:network:NspAccessRule");
        var props = (Dictionary<string, object?>)rule["properties"]!;
        Assert.Equal(new object?[] { "AzureMonitor" }, ((IEnumerable<object?>)props["serviceTags"]!).ToArray());
    }

    [Fact]
    public void Service_tags_are_omitted_when_empty()
    {
        var builder = DistributedApplication.CreateBuilder();
        var nsp = builder.AddPulumiNetworkSecurityPerimeter("nsp", builder.Rg("nsp"))
            .WithAccessRule(new AzureNspAccessRule { Name = "r", Direction = NetworkSecurityPerimeterAccessRuleDirection.Inbound });
        nsp.WithPulumiStack(builder.AddPulumiStack("s", "dev"));
        var program = new PulumiProgram();
        var contribute = typeof(PulumiNetworkSecurityPerimeterResource).GetMethod("ContributeResourcesAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        ((Task)contribute.Invoke(nsp.Resource, [program, null, "rg", "westus"])!).GetAwaiter().GetResult();

        var rule = program.Resources.Values.OfType<Dictionary<string, object?>>()
            .Single(r => (string?)r["type"] == "azure-native:network:NspAccessRule");
        Assert.DoesNotContain("serviceTags", ((Dictionary<string, object?>)rule["properties"]!).Keys);
    }
}
