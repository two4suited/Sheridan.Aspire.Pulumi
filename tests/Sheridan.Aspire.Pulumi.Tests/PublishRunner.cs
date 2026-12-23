using Aspire.Hosting;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Runs the real <c>aspire publish</c> pipeline of an AppHost in-process and returns the generated programs, checked against the azure-native schema.</summary>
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
                DisableDashboard = true, // otherwise Aspire waits forever at a prompt for a parameter without a value
            });
            model(builder);
            using var app = builder.Build();
            var error = await Record.ExceptionAsync(() => app.RunAsync());
            var files = Directory.GetFiles(dir, "Pulumi.yaml", SearchOption.AllDirectories);
            var programs = files.Select(File.ReadAllText).ToList();
            var problems = programs.SelectMany(SchemaCheck.Problems).ToList();
            Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
            return (string.Concat(programs), error);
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
