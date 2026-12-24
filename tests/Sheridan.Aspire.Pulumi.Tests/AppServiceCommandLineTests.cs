using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Logging.Abstractions;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class AppServiceCommandLineTests
{
    private static readonly string ApiPath = TestProjects.Create("CommandLine.Api.csproj");

    [Fact]
    public async Task Only_an_app_with_arguments_or_an_entrypoint_is_warned_about()
    {
        var builder = DistributedApplication.CreateBuilder(["--operation", "publish"]);
        var plain = builder.AddDotnetProject("plain", ApiPath);
        var withArgs = builder.AddDotnetProject("with-args", ApiPath).WithArgs("--verbose");
        var entrypoint = builder.AddContainer("entry", "nginx").WithEntrypoint("/start");

        var throws = builder.AddContainer("throws", "nginx").WithArgs(_ => throw new InvalidOperationException("no port yet"));

        Task<bool> Has(IResource r) => AzureAppServiceEnvironmentResource.HasCommandLineAsync(r, builder.ExecutionContext, NullLogger.Instance, default);

        Assert.False(await Has(plain.Resource));
        Assert.True(await Has(withArgs.Resource));
        Assert.True(await Has(entrypoint.Resource));
        Assert.True(await Has(throws.Resource));
    }
}
