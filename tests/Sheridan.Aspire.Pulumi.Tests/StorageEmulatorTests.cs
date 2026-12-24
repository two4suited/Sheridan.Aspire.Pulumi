using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public sealed class StorageEmulatorTests
{
    private static async Task<List<string>> ArgsAsync(IResource resource)
    {
        var args = new List<object>();
        foreach (var callback in resource.Annotations.OfType<CommandLineArgsCallbackAnnotation>())
            await callback.Callback(new CommandLineArgsCallbackContext(args, resource));
        return args.Select(a => a.ToString()!).ToList();
    }

    [Fact]
    public async Task RunAsEmulator_uses_the_upstream_azurite_arguments_and_image()
    {
        var builder = DistributedApplication.CreateBuilder();
        var storage = builder.AddPulumiStorage("storage", builder.Rg("storage")).RunAsEmulator();
        var emulator = storage.Resource.Emulator!;

        Assert.Equal(
            ["azurite", "-l", "/data", "--blobHost", "0.0.0.0", "--queueHost", "0.0.0.0", "--tableHost", "0.0.0.0",
             "--disableProductStyleUrl", "--skipApiVersionCheck"],
            await ArgsAsync(emulator));
        var image = emulator.Annotations.OfType<ContainerImageAnnotation>().Single();
        Assert.Equal("mcr.microsoft.com", image.Registry);
        Assert.Equal("azure-storage/azurite", image.Image);
        Assert.Equal("3.37.0", image.Tag);
    }

    [Fact]
    public async Task Emulator_connection_strings_use_the_IPv4_address()
    {
        var builder = DistributedApplication.CreateBuilder();
        var storage = builder.AddPulumiStorage("storage", builder.Rg("storage")).RunAsEmulator();
        var blobs = storage.AddBlobs("blobs");
        // Not an emulator port (10000-10002): on those the blob client reads the account from the path for any host.
        var port = 54321;
        foreach (var endpoint in storage.Resource.Emulator!.Annotations.OfType<EndpointAnnotation>())
            endpoint.AllocatedEndpoint = new AllocatedEndpoint(endpoint, "localhost", port++);

        var connectionString = await blobs.Resource.ConnectionStringExpression.GetValueAsync(default);

        // Azure.Storage.Blobs takes the account in the path for the container when the host is a name.
        Assert.Contains("BlobEndpoint=http://127.0.0.1:", connectionString);
        var client = new global::Azure.Storage.Blobs.BlobServiceClient(connectionString);
        var blob = client.GetBlobContainerClient("uploads").GetBlobClient("file");
        Assert.EndsWith("/devstoreaccount1/uploads/file", blob.Uri.AbsolutePath);

        // The Functions settings are composed separately.
        var settings = new Dictionary<string, object>();
        storage.Resource.ApplyFunctionsConfiguration(settings, "host", blobs: true);
        var functions = await ((ReferenceExpression)settings["host"]).GetValueAsync(default);
        Assert.Equal(3, functions!.Split("Endpoint=http://127.0.0.1:").Length - 1);
    }

    [Fact]
    public void RunAsEmulator_twice_throws()
    {
        var builder = DistributedApplication.CreateBuilder();
        var storage = builder.AddPulumiStorage("storage", builder.Rg("storage")).RunAsEmulator();
        Assert.Throws<InvalidOperationException>(() => storage.RunAsEmulator());
    }

    [Fact]
    public async Task WithApiVersionCheck_toggles_skipApiVersionCheck()
    {
        var builder = DistributedApplication.CreateBuilder();
        var storage = builder.AddPulumiStorage("storage", builder.Rg("storage")).RunAsEmulator(c => c.WithApiVersionCheck());
        Assert.DoesNotContain("--skipApiVersionCheck", await ArgsAsync(storage.Resource.Emulator!));

        var other = builder.AddPulumiStorage("other", builder.Rg("other")).RunAsEmulator(c => c.WithApiVersionCheck().WithApiVersionCheck(false));
        Assert.Single(await ArgsAsync(other.Resource.Emulator!), "--skipApiVersionCheck");
    }

    [Fact]
    public void ConfigureContainer_can_set_ports_and_data_mounts()
    {
        var builder = DistributedApplication.CreateBuilder();
        var storage = builder.AddPulumiStorage("storage", builder.Rg("storage")).RunAsEmulator(c => c
            .WithBlobPort(11000).WithQueuePort(11001).WithTablePort(11002)
            .WithDataVolume("azurite-data"));
        var emulator = storage.Resource.Emulator!;

        var endpoints = emulator.Annotations.OfType<EndpointAnnotation>().ToDictionary(e => e.Name);
        Assert.Equal(11000, endpoints["blob"].Port);
        Assert.Equal(11001, endpoints["queue"].Port);
        Assert.Equal(11002, endpoints["table"].Port);
        Assert.Equal(10000, endpoints["blob"].TargetPort);

        var mounts = emulator.Annotations.OfType<ContainerMountAnnotation>().ToList();
        Assert.Contains(mounts, m => m.Type == ContainerMountType.Volume && m.Source == "azurite-data" && m.Target == "/data");

        // Aspire 17 rejects a bind mount and a volume on the same target, so a bind mount gets its own emulator.
        var bound = builder.AddPulumiStorage("bound", builder.Rg("bound")).RunAsEmulator(c => c.WithDataBindMount("custom"));
        Assert.Contains(bound.Resource.Emulator!.Annotations.OfType<ContainerMountAnnotation>(),
            m => m.Type == ContainerMountType.BindMount && m.Target == "/data");
    }

    [Fact]
    public void Default_data_mount_names_follow_the_storage_resource_name()
    {
        var builder = DistributedApplication.CreateBuilder();
        var volumes = builder.AddPulumiStorage("files", builder.Rg("files")).RunAsEmulator(c => c.WithDataVolume());
        var binds = builder.AddPulumiStorage("filesbind", builder.Rg("filesbind")).RunAsEmulator(c => c.WithDataBindMount());
        var volumeMounts = volumes.Resource.Emulator!.Annotations.OfType<ContainerMountAnnotation>().ToList();
        var bindMounts = binds.Resource.Emulator!.Annotations.OfType<ContainerMountAnnotation>().ToList();

        Assert.EndsWith("-files-data", volumeMounts.Single(m => m.Type == ContainerMountType.Volume).Source);
        Assert.EndsWith(".azurite/filesbind", bindMounts.Single(m => m.Type == ContainerMountType.BindMount).Source!.Replace('\\', '/'));
    }

    [Fact]
    public void RunAsEmulator_is_a_no_op_in_publish_mode()
    {
        var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions { Args = ["--publisher", "manifest"], DisableDashboard = true });
        var storage = builder.AddPulumiStorage("storage", builder.Rg("storage")).RunAsEmulator();
        Assert.Null(storage.Resource.Emulator);
    }
}
