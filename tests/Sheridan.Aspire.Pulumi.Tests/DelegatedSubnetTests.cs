using System.Text.RegularExpressions;
using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public sealed class DelegatedSubnetTests
{
    private const string AcaService = "Microsoft.App/environments";

    [Fact]
    public async Task Container_apps_subnet_is_delegated()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            var subnet = builder.AddPulumiVirtualNetwork("vnet", builder.Rg("vnet")).AddSubnet("aca", "10.0.0.0/23");
            builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env")).WithDelegatedSubnet(subnet);
        });

        Assert.Matches(new Regex(@"delegations:\s+-\s+name: ""?Microsoft\.App/environments""?\s+serviceName: ""?Microsoft\.App/environments"), yaml);
        Assert.Contains("infrastructureSubnetId: \"${vnetaca.id}\"", yaml);
    }

    [Fact]
    public void Delegation_is_added_once_and_keeps_an_explicit_name()
    {
        var builder = DistributedApplication.CreateBuilder();
        var vnet = builder.AddPulumiVirtualNetwork("vnet", builder.Rg("vnet"));
        var before = vnet.AddSubnet("before", "10.0.0.0/23").WithServiceDelegation(AcaService, "mine");
        builder.AddPulumiAzureContainerAppEnvironment("env1", builder.Rg("env1")).WithDelegatedSubnet(before).WithDelegatedSubnet(before);
        var after = vnet.AddSubnet("after", "10.0.2.0/23");
        builder.AddPulumiAzureContainerAppEnvironment("env2", builder.Rg("env2")).WithDelegatedSubnet(after);
        after.WithServiceDelegation(AcaService);

        Assert.Equal([(AcaService, "mine")], before.Resource.Delegations);
        Assert.Equal([(AcaService, AcaService)], after.Resource.Delegations);
    }

    [Fact]
    public void Conflicting_delegation_or_second_subnet_throws()
    {
        var builder = DistributedApplication.CreateBuilder();
        var vnet = builder.AddPulumiVirtualNetwork("vnet", builder.Rg("vnet"));
        var env = builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env"));
        var other = vnet.AddSubnet("other", "10.0.0.0/23").WithServiceDelegation("Microsoft.Web/serverFarms");
        Assert.Contains("Microsoft.Web/serverFarms", Assert.Throws<InvalidOperationException>(() => env.WithDelegatedSubnet(other)).Message);

        env.WithDelegatedSubnet(vnet.AddSubnet("first", "10.0.2.0/23"));
        Assert.Contains("'first'", Assert.Throws<InvalidOperationException>(() => env.WithDelegatedSubnet(vnet.AddSubnet("second", "10.0.4.0/23"))).Message);
    }

    [Fact]
    public async Task Delegation_changed_afterwards_is_an_error()
    {
        var (_, error) = await PublishRunner.PublishAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            var subnet = builder.AddPulumiVirtualNetwork("vnet", builder.Rg("vnet")).AddSubnet("aca", "10.0.0.0/23");
            builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env")).WithDelegatedSubnet(subnet);
            subnet.WithServiceDelegation("Microsoft.Web/serverFarms");
        });

        Assert.Contains("must be delegated to 'Microsoft.App/environments' only", error?.ToString());
    }
}
