using System.Net;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Sheridan.Aspire.Pulumi.Azure.Sandboxes;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public sealed class SandboxCleanupTests
{
    private static readonly Dictionary<string, string> Owned = new() { ["aspire-owner"] = "me", ["aspire-resource"] = "web" };

    private static Dictionary<string, string> Labels(string owner, string resource, string deploy) =>
        new() { ["aspire-owner"] = owner, ["aspire-resource"] = resource, ["aspire-deploy"] = deploy };

    [Fact]
    public void Only_items_with_the_labels_of_the_deployment_are_deleted()
    {
        Assert.True(AzureSandboxDeployment.IsDeletable(Labels("me", "web", "old"), Owned, "new"));
        Assert.True(AzureSandboxDeployment.IsDeletable(Labels("me", "web", "new"), Owned, keepDeployId: null));

        Assert.False(AzureSandboxDeployment.IsDeletable(Labels("me", "web", "new"), Owned, "new"));
        Assert.False(AzureSandboxDeployment.IsDeletable(Labels("other", "web", "old"), Owned, "new"));
        Assert.False(AzureSandboxDeployment.IsDeletable(Labels("me", "api", "old"), Owned, "new"));
        Assert.False(AzureSandboxDeployment.IsDeletable([], Owned, keepDeployId: null));
        Assert.False(AzureSandboxDeployment.IsDeletable(null, Owned, keepDeployId: null));
    }

    [Fact]
    public async Task Cleanup_leaves_other_items_alone_when_the_service_does_not_filter()
    {
        var service = new UnfilteredService();
        var client = new AzureDevComputeClient(new HttpClient(service), new FakeCredential(), NullLogger.Instance);

        await AzureSandboxDeployment.DeleteLabeledCoreAsync(NullLogger.Instance, client, new("sub", "rg", "group", "eastus"), Owned,
            keepDeployId: "new", throwOnError: true, CancellationToken.None);

        Assert.Equal(["sandboxes/old", "diskimages/old"], service.Deleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_suspended_sandbox_is_deleted_although_its_port_cannot_be_removed(bool throwOnError)
    {
        var service = new SuspendedService();
        var client = new AzureDevComputeClient(new HttpClient(service), new FakeCredential(), NullLogger.Instance);

        await AzureSandboxDeployment.DeleteLabeledCoreAsync(NullLogger.Instance, client, new("sub", "rg", "group", "eastus"), Owned,
            keepDeployId: null, throwOnError, CancellationToken.None);

        Assert.Equal(["sandboxes/idle", "diskimages/idle"], service.Deleted);
    }

    /// <summary>One sandbox with a port, which the service refuses to remove because the sandbox is not running.</summary>
    private sealed class SuspendedService : HttpMessageHandler
    {
        public List<string> Deleted { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/ports/remove", StringComparison.Ordinal)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict));
            if (request.Method == HttpMethod.Delete) Deleted.Add(string.Join('/', path.Split('/')[^2..]));
            object[] items = [new { id = "idle", labels = Labels("me", "web", "old"), ports = new[] { new { port = 80 } } }];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(items), System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    /// <summary>Returns every sandbox and disk image of the group, whatever the <c>labels</c> query says.</summary>
    private sealed class UnfilteredService : HttpMessageHandler
    {
        public List<string> Deleted { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Delete) Deleted.Add(string.Join('/', path.Split('/')[^2..]));
            object[] items =
            [
                new { id = "old", labels = Labels("me", "web", "old") },
                new { id = "current", labels = Labels("me", "web", "new") },
                new { id = "someone-elses", labels = Labels("other", "web", "old") },
                new { id = "unlabelled" },
            ];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(items), System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => new("token", DateTimeOffset.MaxValue);
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }
}
