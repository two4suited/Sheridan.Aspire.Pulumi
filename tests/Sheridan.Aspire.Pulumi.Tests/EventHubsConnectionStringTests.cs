using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.EventHubs;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>The shapes Aspire.Azure.Messaging.EventHubs parses: a value without ';' is the namespace itself.</summary>
public sealed class EventHubsConnectionStringTests
{
    [Fact]
    public void Namespace_is_the_bare_endpoint_and_hubs_add_their_entity_path()
    {
        var builder = DistributedApplication.CreateBuilder();
        var hubs = builder.AddPulumiEventHubs("events", builder.Rg("events"));
        var hub = hubs.AddHub("telemetry");
        var group = hub.AddConsumerGroup("processor");
        var endpoint = hubs.Resource.EventHubsEndpoint.ValueExpression;

        Assert.Equal(endpoint, hubs.Resource.ConnectionStringExpression.ValueExpression);
        Assert.Equal($"Endpoint={endpoint};EntityPath=telemetry", hub.Resource.ConnectionStringExpression.ValueExpression);
        Assert.Equal($"Endpoint={endpoint};EntityPath=telemetry;ConsumerGroup=processor", group.Resource.ConnectionStringExpression.ValueExpression);
    }
}
