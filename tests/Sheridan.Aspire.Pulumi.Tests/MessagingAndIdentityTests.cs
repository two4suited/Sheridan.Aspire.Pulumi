using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.EntraId;
using Sheridan.Aspire.Pulumi.Azure.SignalR;
using Sheridan.Aspire.Pulumi.Azure.WebPubSub;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>SignalR roles, Web PubSub event handlers and existing user-assigned identities in the generated program.</summary>
public sealed class MessagingAndIdentityTests
{
    private static readonly string ApiPath = TestProjects.Create("Messaging.Api.csproj");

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

    [Theory]
    [InlineData(AzureSignalRServiceMode.Default, false)]
    [InlineData(AzureSignalRServiceMode.Serverless, true)]
    public async Task Serverless_SignalR_apps_may_use_the_rest_api(AzureSignalRServiceMode mode, bool restApi)
    {
        var yaml = await FlatAsync(builder =>
        {
            builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env"));
            builder.AddProject("api", ApiPath).WithReference(builder.AddPulumiSignalR("signalr", builder.Rg("signalr"), mode));
        });

        Assert.Contains("signalrenvSignalRAppServer:", yaml);
        Assert.Equal(restApi, yaml.Contains("signalrenvSignalRRestApiOwner:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Event_handlers_receive_all_user_events_by_default_and_can_authenticate()
    {
        var yaml = await FlatAsync(builder =>
        {
            var hub = builder.AddPulumiAzureWebPubSub("wps", builder.Rg("wps")).AddHub("chat");
            hub.AddEventHandler("https://a.example.com");
            hub.AddEventHandler(ReferenceExpression.Create($"https://b.example.com"), "message", authSettings: new() { ManagedIdentityResource = "api://handler" });
            Assert.Throws<ArgumentException>(() => hub.AddEventHandler("https://c.example.com", ""));
        });

        Assert.Contains("urlTemplate: https://a.example.com userEventPattern: * - urlTemplate: https://b.example.com userEventPattern: message "
            + "auth: type: ManagedIdentity managedIdentity: resource: api://handler", yaml);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_existing_identity_is_looked_up_and_gets_the_credentials(bool configuredGroup)
    {
        var yaml = await FlatAsync(builder =>
        {
            var identity = builder.AddPulumiAzureUserAssignedIdentity("release",
                configuredGroup ? builder.AddPulumiAzureResourceGroup("platform").AsExisting("platform-rg") : builder.Rg("release"));
            _ = configuredGroup ? identity.AsExisting("shared") : identity.AsExisting("shared", "platform-rg");
            identity.WithFederatedCredential("azure-devops", "https://issuer.example.com", "subject");
        });

        Assert.Contains("release: fn::invoke: function: azure-native:managedidentity:getUserAssignedIdentity arguments: resourceGroupName: platform-rg resourceName: shared", yaml);
        Assert.DoesNotContain("azure-native:managedidentity:UserAssignedIdentity", yaml);
        // Without an existing group, the one the identity was added with is still created.
        Assert.Equal(!configuredGroup, yaml.Contains("azure-native:resources:ResourceGroup"));
        Assert.Contains("type: azure-native:managedidentity:FederatedIdentityCredential properties: resourceGroupName: platform-rg resourceName: ${release.name}", yaml);
        Assert.Contains("releaseId: ${release.id} releaseClientId: ${release.clientId} releasePrincipalId: ${release.principalId} "
            + "releasePrincipalName: ${release.name} releaseResourceGroup: platform-rg", yaml);
    }

    [Fact]
    public async Task An_existing_identity_without_a_resource_group_fails()
    {
        var (_, error) = await PublishRunner.PublishAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            builder.AddPulumiAzureUserAssignedIdentity("release", builder.Rg("release")).PublishAsExisting("shared");
        });

        Assert.Contains("no resource group is known", error?.ToString());
    }

    [Fact]
    public async Task An_existing_identity_can_pull_images_for_container_apps()
    {
        var yaml = await FlatAsync(builder =>
        {
            var identity = builder.AddPulumiAzureUserAssignedIdentity("pull", builder.Rg("pull")).AsExisting("shared", "platform-rg");
            builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env")).WithAcrPullIdentity(identity);
            builder.AddProject("api", ApiPath);
        });

        Assert.DoesNotContain("- ${pull} ", yaml); // a lookup can't be in dependsOn
        Assert.Contains("${pull.id}", yaml);
    }

    [Fact]
    public void Permissions_on_a_scope_of_an_existing_registration_need_its_id()
    {
        var builder = DistributedApplication.CreateBuilder();
        var id = Guid.NewGuid();
        var api = builder.AddPulumiExistingEntraApplication("existing-api", "11111111-1111-1111-1111-111111111111", "22222222-2222-2222-2222-222222222222")
            .WithScope("Read", "Read").WithScope("Write", "Write", s => s.Id = id);
        var client = builder.AddPulumiEntraId("client");

        Assert.Contains("EntraIdScope.Id", Assert.Throws<InvalidOperationException>(() => client.WithApiPermissions(api, "Read")).Message);
        client.WithApiPermissions(api, "Write");
        Assert.Equal(id, api.Resource.GetScopeId("Write"));
        Assert.NotNull(api.Resource.GetScopeUri("Read")); // only the name is needed
    }
}
