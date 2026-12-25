using System.Net;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Azure.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Sandboxes;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>The sandbox group's program, and what the deployment tells the sandbox service: ports, egress, lifecycle and retries.</summary>
public sealed class SandboxDeploymentTests
{
    private static AzureSandboxContainerResource Sandbox(Action<IResourceBuilder<ContainerResource>> configure, AzureSandboxOptions? options = null)
    {
        var builder = DistributedApplication.CreateBuilder(["--operation", "publish", "--step", "publish"]);
        var group = builder.AddPulumiSandboxGroup("sandboxes", builder.Rg("sandboxes"));
        var web = builder.AddContainer("web", "nginx").PublishAsAzureSandbox(options);
        configure(web);
        return new AzureSandboxContainerResource("web-sandbox", web.Resource, group.Resource);
    }

    [Fact]
    public async Task A_new_group_has_an_identity_and_the_deployer_can_manage_it()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            b.AddPulumiSandboxGroup("sandboxes", b.Rg("sandboxes")).WithSystemAssignedIdentity();
        });

        Assert.Contains("resourceProviderNamespace: \"Microsoft.App\"", yaml);
        Assert.Contains("resourceType: \"sandboxGroups\"", yaml);
        Assert.Contains("type: \"SystemAssigned, UserAssigned\"", yaml);
        Assert.Contains("sandboxesAcrPull:", yaml);
        Assert.Contains("principalId: \"${clientConfig.objectId}\"", yaml);
        Assert.Contains("roleDefinitions/c24cf47c-5077-412d-a19c-45202126392c", yaml); // Container Apps SandboxGroup Data Owner
    }

    [Fact]
    public async Task An_existing_group_is_looked_up()
    {
        var yaml = await PublishRunner.YamlAsync(b =>
        {
            b.AddPulumiStack("my-app", "dev");
            b.AddPulumiSandboxGroup("sandboxes", b.Rg("sandboxes")).PublishAsExisting("shared", "shared-rg")
                .WithAcrPullIdentity(b.AddPulumiAzureUserAssignedIdentity("pull", b.Rg("pull")));
        });

        Assert.Contains("function: \"azure-native:resources:getResource\"", yaml);
        Assert.DoesNotContain("type: \"azure-native:resources:Resource\"", yaml);
    }

    [Fact]
    public void Only_external_endpoints_get_a_port_and_only_opted_in_ones_are_anonymous()
    {
        var sandbox = Sandbox(web => web
                .WithHttpEndpoint(targetPort: 80, name: "public").WithEndpoint("public", e => e.IsExternal = true)
                .WithHttpEndpoint(targetPort: 81, name: "signed-in").WithEndpoint("signed-in", e => e.IsExternal = true)
                .WithHttpEndpoint(targetPort: 82, name: "internal"),
            new() { Endpoints = [new() { Name = "public", Anonymous = true }] });

        Assert.Equal([(80, true), (81, false)],
            AzureSandboxDeployment.ResolveSandboxEndpoints(sandbox).Select(e => (e.TargetPort, e.Anonymous == true)));

        Assert.True(AzureSandboxDeployment.CreatePortAuthConfig(anonymous: true, "tenant").Anonymous);
        var signedIn = AzureSandboxDeployment.CreatePortAuthConfig(anonymous: false, "tenant");
        Assert.Equal(["tenant"], signedIn.EntraId!.TenantIds);
        Assert.Null(signedIn.Anonymous);
        Assert.True(signedIn.EntraId!.Enabled);
    }

    [Fact]
    public void Endpoints_that_a_sandbox_cannot_serve_are_rejected()
    {
        Assert.Throws<NotSupportedException>(() => AzureSandboxDeployment.ResolveSandboxEndpoints(
            Sandbox(web => web.WithEndpoint(targetPort: 5432, name: "tcp", isExternal: true))));
        Assert.Contains("missing", Assert.Throws<InvalidOperationException>(() => AzureSandboxDeployment.ResolveSandboxEndpoints(
            Sandbox(web => web.WithHttpEndpoint(targetPort: 80), new() { Endpoints = [new() { Name = "missing", Anonymous = true }] }))).Message);
    }

    [Fact]
    public void Only_the_identity_of_a_sandbox_is_available_to_it()
    {
        Assert.Equal([("/ids/own", "All"), ("system", "None"), ("/ids/pull", "None")],
            AzureSandboxDeployment.CreateIdentitySettings("/ids/own", ["/ids/pull", "/ids/OWN"]).Select(s => (s.Identity, s.Lifecycle)));
        Assert.All(AzureSandboxDeployment.CreateIdentitySettings(null, ["/ids/pull"]), s => Assert.Equal("None", s.Lifecycle));
    }

    [Fact]
    public void An_auto_suspend_policy_has_a_mode()
    {
        var sandbox = Sandbox(web => web.WithHttpEndpoint(targetPort: 80), new() { AutoSuspendEnabled = true });
        Assert.Equal("Memory", AzureSandboxDeployment.CreateLifecyclePolicy(sandbox.TargetResource)!.AutoSuspendPolicy!.Mode);
    }

    [Fact]
    public void Egress_is_denied_except_for_the_hosts_in_use()
    {
        var policy = AzureSandboxDeployment.CreateEgressPolicy(["b.example", "A.example", "a.example", "*", "0.0.0.0", "not a host"]);

        Assert.Equal("Deny", policy.DefaultAction);
        Assert.Equal(["a.example", "b.example"], policy.HostRules.Select(r => r.Pattern.ToLowerInvariant()));
        Assert.All(policy.HostRules, r => Assert.Equal("Allow", r.Action));
    }

    [Fact]
    public void The_lifecycle_policy_follows_the_options()
    {
        Assert.Null(AzureSandboxDeployment.CreateLifecyclePolicy(Sandbox(_ => { }).TargetResource));

        var policy = AzureSandboxDeployment.CreateLifecyclePolicy(Sandbox(_ => { }, new()
        {
            AutoSuspendEnabled = true, AutoSuspendInterval = TimeSpan.FromMinutes(5), AutoSuspendMode = AzureSandboxAutoSuspendMode.Disk,
            AutoDeleteEnabled = true, AutoDeleteInterval = TimeSpan.FromDays(1), AutoDeleteTrigger = AzureSandboxAutoDeleteTrigger.AfterCreation,
        }).TargetResource)!;
        Assert.Equal((true, 300, "Disk"), (policy.AutoSuspendPolicy!.Enabled, policy.AutoSuspendPolicy.Interval, policy.AutoSuspendPolicy.Mode));
        Assert.Equal((true, 86400, "AfterCreation"), (policy.AutoDeletePolicy!.Enabled, policy.AutoDeletePolicy.DeleteIntervalInSeconds, policy.AutoDeletePolicy.Trigger));

        Assert.Throws<ArgumentException>(() =>
            Sandbox(_ => { }, new() { AutoSuspendEnabled = true, AutoSuspendInterval = TimeSpan.FromMilliseconds(1500) }));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, true, true)] // the role assignment of the deployer may not have propagated
    [InlineData(HttpStatusCode.TooManyRequests, true, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true, false)] // a create may have been carried out
    [InlineData(HttpStatusCode.BadRequest, false, false)]
    public async Task Failed_requests_are_retried_when_that_is_safe(HttpStatusCode status, bool retriesDelete, bool retriesCreate)
    {
        async Task<int> RequestsAsync(Func<AzureDevComputeClient, Task> call)
        {
            var service = new FailsOnce(status);
            var error = await Record.ExceptionAsync(() => call(new(new HttpClient(service), new FakeCredential(), NullLogger.Instance, TimeSpan.Zero)));
            Assert.Equal(service.Requests == 1, error is InvalidOperationException);
            return service.Requests;
        }
        var scope = new AzureDevComputeResourceScope("sub", "rg", "group", "eastus");

        Assert.Equal(retriesDelete ? 2 : 1, await RequestsAsync(c => c.DeleteSandboxAsync(scope, "id", CancellationToken.None)));
        Assert.Equal(retriesCreate ? 2 : 1, await RequestsAsync(c => c.CreateDiskImageAsync(scope, new() { Source = new() { ImageUrl = "nginx" } }, CancellationToken.None)));
    }

    private sealed class FailsOnce(HttpStatusCode status) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(++Requests == 1 ? status : HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { id = "id" }), System.Text.Encoding.UTF8, "application/json"),
            });
    }

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => new("token", DateTimeOffset.MaxValue);
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }
}
