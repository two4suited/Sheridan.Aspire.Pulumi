using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.ApiManagement;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Network security rules, NAT gateways, AKS networking and API Management operations and policies in the generated program.</summary>
public sealed class NetworkingTests
{
    private static readonly string ApiPath = TestProjects.Create("Networking.Api.csproj");

    // The writer quotes every value and puts one key or list item on a line; the tests need neither.
    private static async Task<string> FlatAsync(Action<IDistributedApplicationBuilder> model)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            model(builder);
        });
        return string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [Fact]
    public async Task Rule_shorthands_that_differ_only_in_protocol_are_both_deployed()
    {
        var yaml = await FlatAsync(builder => builder.AddPulumiVirtualNetwork("vnet", builder.Rg("vnet")).AddSubnet("apps", "10.0.0.0/24")
            .AllowInbound(port: "53", protocol: SecurityRuleProtocol.Tcp)
            .AllowInbound(port: "53", protocol: SecurityRuleProtocol.Udp)
            .AllowInbound(port: "532"));

        Assert.Equal(3, Count(yaml, "type: azure-native:network:SecurityRule "));
        Assert.Contains("securityRuleName: allow-inbound-53 priority: 100 ", yaml);
        Assert.Contains("securityRuleName: allow-inbound-53-2 priority: 200 ", yaml);
        Assert.Contains("securityRuleName: allow-inbound-532 priority: 300 ", yaml);
    }

    [Fact]
    public async Task Two_rules_with_the_same_name_fail()
    {
        var (_, error) = await PublishRunner.PublishAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            builder.AddPulumiNetworkSecurityGroup("nsg", builder.Rg("nsg"))
                .WithSecurityRule(new AzureSecurityRule { Name = "web", Priority = 100 })
                .WithSecurityRule(new AzureSecurityRule { Name = "Web", Priority = 110 });
        });

        Assert.Contains("more than one security rule named 'web'", error?.ToString());
    }

    [Fact]
    public void A_group_created_by_the_shorthands_is_not_replaced()
    {
        var builder = DistributedApplication.CreateBuilder();
        var vnet = builder.AddPulumiVirtualNetwork("vnet", builder.Rg("vnet"));
        var nsg = builder.AddPulumiNetworkSecurityGroup("nsg", builder.Rg("nsg"));
        var first = vnet.AddSubnet("first", "10.0.0.0/24").AllowInbound(port: "443");
        Assert.Throws<InvalidOperationException>(() => first.WithNetworkSecurityGroup(nsg));

        vnet.AddSubnet("second", "10.0.1.0/24").WithNetworkSecurityGroup(nsg).AllowInbound(port: "443");
        Assert.Single(nsg.Resource.SecurityRules);
    }

    [Theory]
    [InlineData(false, "publicIpAddresses: - id: ${natPip.id}")]
    [InlineData(true, "publicIpAddresses: - id: ${egress.id}")]
    public async Task A_nat_gateway_always_has_a_public_ip_address(bool given, string expected)
    {
        var yaml = await FlatAsync(builder =>
        {
            var nat = builder.AddPulumiNatGateway("nat", builder.Rg("nat")).ConfigureInfrastructure(infra => Assert.Equal(given, infra.PublicIPAddress is null));
            if (given) nat.WithPublicIPAddress(builder.AddPulumiPublicIPAddress("egress", builder.Rg("egress")));
        });

        Assert.Contains(expected, yaml);
        Assert.Equal(1, Count(yaml, "type: azure-native:network:PublicIPAddress "));
        Assert.Contains("publicIPAllocationMethod: Static sku: name: Standard", yaml);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_gateway_has_one_https_listener_per_hostname(int hostnames)
    {
        var yaml = await FlatAsync(builder =>
        {
            var aks = builder.AddPulumiKubernetes("aks", builder.Rg("aks"));
            var api = builder.AddProject("api", ApiPath).WithHttpEndpoint(targetPort: 8080).WithExternalHttpEndpoints();
            var gateway = aks.AddGateway("public").WithGatewayClass("nginx").WithRoute("/", api.GetEndpoint("http")).WithTls("cert-a").WithTls("cert-b");
            for (var i = 0; i < hostnames; i++) gateway.WithHostname($"h{i}.example.com");
        });

        const string Https = " protocol: HTTPS port: 443 tls: mode: Terminate certificateRefs: - name: cert-a - name: cert-b allowedRoutes: namespaces: from: Same";
        Assert.Equal(Math.Max(1, hostnames), Count(yaml, "protocol: HTTPS"));
        Assert.Contains("name: https" + Https + (hostnames > 0 ? " hostname: h0.example.com" : ""), yaml);
        if (hostnames > 1) Assert.Contains("name: https-1" + Https + " hostname: h1.example.com", yaml);
    }

    [Fact]
    public async Task The_cluster_identity_can_join_every_node_subnet()
    {
        var yaml = await FlatAsync(builder =>
        {
            var vnet = builder.AddPulumiVirtualNetwork("vnet", builder.Rg("vnet"));
            var aks = builder.AddPulumiKubernetes("aks", builder.Rg("aks")).WithSubnet(vnet.AddSubnet("nodes", "10.0.0.0/20"));
            aks.AddNodePool("extra").WithSubnet(vnet.AddSubnet("extra-nodes", "10.0.16.0/20"));
        });

        Assert.Equal(2, Count(yaml, "principalId: ${aks.identity.principalId}"));
        foreach (var subnet in new[] { "vnetnodes", "vnetextraNodes" })
            Assert.Contains($"aksNodeSubnetJoin{subnet}: type: azure-native:authorization:RoleAssignment properties: principalId: ${{aks.identity.principalId}} "
                + $"roleDefinitionId: /subscriptions/${{clientConfig.subscriptionId}}/providers/Microsoft.Authorization/roleDefinitions/4d97b98b-1d4f-4787-a291-c67834d212e7 scope: ${{{subnet}.id}}", yaml);
    }

    [Fact]
    public async Task A_user_assigned_control_plane_can_join_the_node_subnets_before_the_cluster_is_created()
    {
        var yaml = await FlatAsync(builder =>
        {
            var hub = builder.AddPulumiVirtualNetwork("hub", builder.Rg("hub"));
            var spoke = builder.AddPulumiVirtualNetwork("spoke", builder.Rg("spoke"), "10.1.0.0/16");
            var aks = builder.AddPulumiKubernetes("aks", builder.Rg("aks")).WithSubnet(spoke.AddSubnet("nodes", "10.1.0.0/20"))
                .AsPrivateCluster(builder.GetOrCreatePrivateDnsZone("privatelink.westus.azmk8s.io", hub.Resource));
            aks.AddNodePool("extra").WithSubnet(hub.AddSubnet("hub-nodes", "10.0.0.0/20"));
        });

        Assert.Contains("aksNodeSubnetJoinspokenodes: type: azure-native:authorization:RoleAssignment properties: principalId: ${aksControlPlaneIdentity.principalId}", yaml);
        Assert.Contains("- ${aksNodeSubnetJoinspokenodes}", yaml[yaml.IndexOf("type: azure-native:containerservice:ManagedCluster ", StringComparison.Ordinal)..]);
        Assert.DoesNotContain("aksNodeSubnetJoinhub", yaml); // covered by the role on the hub network
    }

    [Fact]
    public async Task The_host_of_a_route_gets_an_https_listener_too()
    {
        var yaml = await FlatAsync(builder =>
        {
            var aks = builder.AddPulumiKubernetes("aks", builder.Rg("aks"));
            var api = builder.AddProject("api", ApiPath).WithHttpEndpoint(targetPort: 8080).WithExternalHttpEndpoints();
            aks.AddGateway("public").WithGatewayClass("nginx").WithTls("cert").WithHostname("a.example.com").WithRoute("c.example.com", "/", api.GetEndpoint("http"));
        });

        Assert.Equal(2, Count(yaml, "protocol: HTTPS"));
        Assert.Contains("from: Same hostname: c.example.com", yaml);
    }

    [Fact]
    public void A_generated_priority_stays_within_the_azure_limit()
    {
        var app = DistributedApplication.CreateBuilder();
        var subnet = app.AddPulumiVirtualNetwork("vnet", app.Rg("vnet")).AddSubnet("apps", "10.0.0.0/24").AllowInbound(port: "443", priority: 4000);
        Assert.Throws<InvalidOperationException>(() => subnet.DenyInbound(port: "80"));
    }

    [Fact]
    public async Task A_cluster_without_a_subnet_gets_no_network_role() =>
        Assert.DoesNotContain("NodeSubnetJoin", await FlatAsync(builder => builder.AddPulumiKubernetes("aks", builder.Rg("aks"))));

    [Theory]
    [InlineData("/people/{id}", new[] { "id" })]
    [InlineData("/files/{*path}?v={v}&w={v}", new[] { "path", "v" })]
    [InlineData("/*", new string[0])]
    public void Template_parameters_are_read_from_the_url(string template, string[] names) =>
        Assert.Equal(names, AzureApiManagementResource.TemplateParameterNames(template));

    [Fact]
    public async Task Api_operations_declare_their_parameters_and_policies_follow_their_named_values()
    {
        var yaml = await FlatAsync(builder =>
        {
            var apim = builder.AddPulumiAzureApiManagement("apim", builder.Rg("apim"), new AzureApiManagementOptions { PublisherEmail = "a@example.com", PublisherName = "A" });
            apim.AddNamedValue("backend-key", "value");
            apim.AddNamedValue("unused", "value");
            var api = apim.AddApi("people", "people");
            api.WithInboundPolicy("<set-header name=\"k\"><value>{{backend-key}}</value></set-header>");
            api.AddOperation("get-person", "GET", "/people/{id}").WithInboundPolicy("<set-header name=\"k\"><value>1</value></set-header>");
        });

        Assert.Contains("templateParameters: - name: id type: string required: true", yaml);
        Assert.Equal(1, Count(yaml, "dependsOn: - ${apimNvBackendKey}"));
        Assert.DoesNotContain("- ${apimNvUnused}", yaml);
    }
}
