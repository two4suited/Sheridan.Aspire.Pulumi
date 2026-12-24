using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.ConnectorNamespace;
using Sheridan.Aspire.Pulumi.Azure.EntraId;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Entra;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Publishes the usage samples of the READMEs that need more than one resource to work together. Keep them in step.</summary>
public sealed class ReadmeSampleTests
{
    private static readonly string ApiPath = TestProjects.Create("Samples.Api.csproj");

    [Fact]
    public async Task Entra_sample_uses_two_different_stacks()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");
            var entraStack = builder.AddPulumiStack("my-app-entra", "entra-dev")
                .WithProjectName("my-app")
                .WithOrganization("my-org")
                .WithEscEnvironment("entra/dev");
            var appRegistration = builder.AddPulumiAzureAdAppRegistration("app-registration")
                .WithPulumiStack(entraStack)
                .WithDisplayName("My API");
            builder.AddDotnetProject("api", ApiPath).WithEnvironment("AzureAd__ClientId", appRegistration.Resource.ClientId);
        });

        Assert.Contains("displayName: \"My API\"", yaml);
    }

    [Fact]
    public async Task Kubernetes_sample_publishes_with_a_gateway_and_a_general_purpose_pool()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");
            var vnet = builder.AddPulumiVirtualNetwork("vnet", builder.Rg("vnet"), "10.1.0.0/16");
            var aks = builder.AddPulumiKubernetes("aks", builder.Rg("aks"))
                .WithSystemNodePool("Standard_D4s_v5", 1, 5)
                .WithSubnet(vnet.AddSubnet("aks-subnet", "10.1.0.0/20"));
            aks.AddNodePool("apps", "Standard_D4s_v5", 1, 5);
            var data = aks.AddPersistentVolume("data").WithCapacity("20Gi");
            var api = builder.AddDotnetProject("api", ApiPath)
                .WithHttpEndpoint()
                .WithExternalHttpEndpoints()
                .WithPersistentVolume(data, "/data", env: "DATA_PATH");
            var alb = aks.AddLoadBalancer("alb", vnet.AddSubnet("alb-subnet", "10.1.16.0/24"));
            aks.AddGateway("public")
                .WithLoadBalancer(alb)
                .WithHostname("example.com")
                .WithRoute("/", api.GetEndpoint("http"));
        });

        Assert.Contains("gatewayClassName: \"azure-alb-external\"", yaml);
        Assert.Contains("agentpool: \"apps\"", yaml);
    }

    [Fact]
    public async Task Connector_namespace_sample_publishes()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");
            var ownerId = "11111111-1111-1111-1111-111111111111";
            var tenantId = "22222222-2222-2222-2222-222222222222";
            var connectors = builder.AddPulumiConnectorNamespace("connectors", builder.Rg("connectors"));
            var office = connectors.AddConnection("office", "office365")
                .WithAccessPolicy("owner", new() { ObjectId = ownerId, TenantId = tenantId });
            connectors.AddMcpServerConfig("mcp", new() { Description = "Mail tools" })
                .WithConnector("office-tools", office, new() { Operations = [new() { Name = "SendEmail" }] })
                .WithAccessPolicy("owner", new()
                {
                    ObjectId = ownerId, TenantId = tenantId, PrincipalType = AzureConnectorNamespaceMcpAccessPolicyPrincipalType.User,
                });
            builder.AddDotnetProject("api", ApiPath).WithReference(office);
        });

        Assert.Contains("office365", yaml);
    }

    [Fact]
    public async Task Entra_id_exposing_an_api_sample_publishes()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");
            var api = builder.AddPulumiEntraId("orders-api")
                .WithApplicationIdUri()
                .WithScope("Orders.Read", "Read orders")
                .WithAppRole(new EntraIdAppRole("Orders.Read", "Read orders", "Read orders.", ["Application"]));
            var web = builder.AddPulumiEntraId("web")
                .WithApiPermissions(api, "Orders.Read")
                .WithApiPermissions(EntraIdApi.MicrosoftGraph, EntraIdApiPermission.Delegated("User.Read"))
                .WithAdminConsent();
            api.WithPreAuthorizedApplication(web, "Orders.Read");
        });

        Assert.Contains("adminConsentDisplayName: \"Read orders\"", yaml);
    }
}
