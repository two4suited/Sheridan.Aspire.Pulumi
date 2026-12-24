using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Sheridan.Aspire.Pulumi.Entra;
using Sheridan.Aspire.Pulumi.Provisioning;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>A PulumiOutputReference assigned to a program value must never be written as its .NET type name.</summary>
public sealed class OutputReferenceSerializationTests
{
    private static async Task<(string Yaml, Exception? Error)> PublishAsync(Action<IDistributedApplicationBuilder> model)
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
            {
                Args = ["--operation", "publish", "--step", "publish", "--output-path", dir],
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

    [Fact]
    public async Task Same_stack_reference_is_written_as_the_expression_behind_the_output()
    {
        var (yaml, error) = await PublishAsync(builder =>
        {
            var stack = builder.AddPulumiStack("app", "dev");
            var storage = builder.AddPulumiAzureStorage("storage", builder.Rg("storage")).WithPulumiStack(stack);
            storage.ConfigureInfrastructure(i => i.AddOutput("copy", storage.Resource.NameOutput));
        });

        Assert.Null(error);
        Assert.Contains("copy: \"${storage.name}\"", yaml);
        Assert.DoesNotContain("Sheridan.Aspire", yaml);
    }

    [Fact]
    public void Reference_to_an_output_declared_by_a_later_contributor_resolves_in_nested_properties_and_orders_the_resources()
    {
        var program = new PulumiProgram();
        var stack = new PulumiStackResource("app", "dev");
        program.Resources["consumer"] = new Dictionary<string, object?>
        {
            ["type"] = "t",
            ["properties"] = new Dictionary<string, object?> { ["list"] = new PulumiOutputReference[] { new(stack, "apiName") } },
        };
        program.AddAppResource("api", new() { ["type"] = "t" });
        program.Outputs["apiName"] = "${api.name}";

        program.ResolveOutputReferences(stack);

        Assert.Contains("- \"${api.name}\"", program.ToYaml("p", "d"));
        Assert.Equal(["consumer"], program.GetDeferredResources());
    }

    [Fact]
    public void Typed_collections_are_written_as_yaml_collections_with_their_references_resolved()
    {
        var stack = new PulumiStackResource("app", "dev");
        var program = new PulumiProgram();
        program.Resources["consumer"] = new Dictionary<string, object?>
        {
            ["type"] = "t",
            ["properties"] = new Dictionary<string, object?>
            {
                ["list"] = new List<PulumiOutputReference> { new(stack, "apiName") },
                ["map"] = new Dictionary<string, PulumiOutputReference> { ["key"] = new(stack, "apiName") },
                ["strings"] = new List<string> { "literal" },
            },
        };
        program.Outputs["apiName"] = "${api.name}";

        program.ResolveOutputReferences(stack);
        var yaml = program.ToYaml("p", "d");

        Assert.Contains("- \"${api.name}\"", yaml);
        Assert.Contains("key: \"${api.name}\"", yaml);
        Assert.Contains("- \"literal\"", yaml);
        Assert.DoesNotContain("System.", yaml);
    }

    [Fact]
    public void Reference_as_a_config_default_fails()
    {
        var stack = new PulumiStackResource("app", "dev");
        var program = new PulumiProgram();
        program.Outputs["x"] = "${api.name}";
        program.AddParameter("p", defaultValue: new PulumiOutputReference(stack, "x"));

        program.ResolveOutputReferences(stack);

        Assert.Throws<InvalidOperationException>(() => program.ToYaml("p", "d"));
    }

    [Fact]
    public async Task Reference_to_another_stack_fails_at_generation()
    {
        var (yaml, error) = await PublishAsync(builder =>
        {
            var main = builder.AddPulumiStack("app", "dev");
            var other = builder.AddPulumiStack("other", "dev");
            var source = builder.AddPulumiAzureStorage("source", builder.Rg("source")).WithPulumiStack(other);
            builder.AddPulumiAzureStorage("storage", builder.Rg("storage")).WithPulumiStack(main)
                .ConfigureInfrastructure(i => i.AddOutput("copy", source.Resource.NameOutput));
        });

        Assert.DoesNotContain("Sheridan.Aspire", yaml);
        Assert.Contains("which Pulumi YAML cannot express", error?.ToString() ?? "");
    }

    [Fact]
    public void Another_stack_and_undeclared_outputs_give_clear_messages()
    {
        var stack = new PulumiStackResource("app", "dev");

        var program = new PulumiProgram();
        program.Outputs["copy"] = new PulumiOutputReference(new PulumiStackResource("other", "dev"), "x");
        var error = Assert.Throws<InvalidOperationException>(() => program.ResolveOutputReferences(stack));
        Assert.Contains("output 'x' of stack 'other'", error.Message);

        program.Outputs.Replace("copy", new PulumiOutputReference(stack, "missing"));
        error = Assert.Throws<InvalidOperationException>(() => program.ResolveOutputReferences(stack));
        Assert.Contains("'missing', which its program does not declare", error.Message);
    }

    [Fact]
    public void Aspire_references_are_never_written_as_their_type_name()
    {
        var reference = new PulumiOutputReference(new PulumiStackResource("app", "dev"), "x");
        var program = new PulumiProgram();
        program.Outputs["copy"] = reference;

        var error = Assert.Throws<InvalidOperationException>(() => program.ToYaml("p", "d"));
        Assert.Contains("{app.outputs.x}", error.Message);
        Assert.Throws<ArgumentException>(() => PulumiExpr.Interpolate("https://", reference));
    }

    [Fact]
    public async Task Entra_readme_environment_snippet_does_not_fail_in_run_mode()
    {
        var builder = DistributedApplication.CreateBuilder();
        var stack = builder.AddPulumiStack("app", "dev");
        var registration = builder.AddPulumiAzureAdAppRegistration("app-registration").WithPulumiStack(stack);
        var api = builder.AddContainer("api", "image");

        // As in src/Sheridan.Aspire.Pulumi.Entra/README.md
        if (builder.ExecutionContext.IsPublishMode)
            api.WithEnvironment("AzureAd__ClientId", registration.Resource.ClientId);
        else
            api.WithEnvironment("AzureAd__ClientId", builder.Configuration["AzureAd:ClientId"]);

        using var app = builder.Build();
        var config = await ExecutionConfigurationBuilder.Create(api.Resource).WithEnvironmentVariablesConfig()
            .BuildAsync(app.Services.GetRequiredService<DistributedApplicationExecutionContext>());

        Assert.Null(config.Exception);
    }
}
