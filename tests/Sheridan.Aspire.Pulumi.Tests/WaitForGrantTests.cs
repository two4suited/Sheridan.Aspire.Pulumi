using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class WaitForGrantTests
{
    [Fact]
    public async Task Waiting_for_a_resource_grants_no_role_on_it()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("app", "dev");
            var group = builder.AddPulumiAzureResourceGroup("group");
            var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group);
            var storage = builder.AddPulumiStorage("storage", group);
            var blobs = storage.AddBlobs("blobs");
            var queues = storage.AddQueues("queues");
            var vault = builder.AddPulumiAzureKeyVault("vault", group);
            builder.AddContainer("api", "nginx").WithHttpEndpoint(targetPort: 80).WithComputeEnvironment(environment)
                .WithReference(blobs).WaitFor(storage).WaitFor(queues).WaitFor(vault);
        });

        // The blob data role, and no queue, table or vault role.
        Assert.Contains("ba92f5b4-2d11-453d-a403-e96b0029c9fe", yaml);
        Assert.DoesNotContain("974c5e8b-45b9-4653-ba55-5f855dd0fb88", yaml);
        Assert.DoesNotContain("0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3", yaml);
        Assert.DoesNotContain("4633458b-17de-408a-b874-0445c86b69e6", yaml);
        Assert.DoesNotContain("00482a5a-887f-4fb3-b363-3b7fe8e74483", yaml);
    }
}
