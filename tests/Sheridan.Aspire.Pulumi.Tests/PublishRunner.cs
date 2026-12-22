using Aspire.Hosting;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Runs the real <c>aspire publish</c> pipeline of an AppHost in-process and returns the generated programs.</summary>
internal static class PublishRunner
{
    /// <summary>The concatenated <c>Pulumi.yaml</c> files (one per stack), and the error the pipeline ended with, if any.</summary>
    public static async Task<(string Yaml, Exception? Error)> PublishAsync(Action<IDistributedApplicationBuilder> model, params string[] args)
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
            {
                Args = ["--operation", "publish", "--step", "publish", "--output-path", dir, .. args],
            });
            model(builder);
            using var app = builder.Build();
            var error = await Record.ExceptionAsync(() => app.RunAsync());
            var files = Directory.GetFiles(dir, "Pulumi.yaml", SearchOption.AllDirectories);
            return (string.Concat(files.Select(File.ReadAllText)), error);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>Publishes a model that must succeed.</summary>
    public static async Task<string> YamlAsync(Action<IDistributedApplicationBuilder> model, params string[] args)
    {
        var (yaml, error) = await PublishAsync(model, args);
        Assert.Null(error);
        Assert.NotEmpty(yaml);
        return yaml;
    }
}
