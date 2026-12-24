using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Provisioning;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

[CollectionDefinition(nameof(FederatedCredentialTests), DisableParallelization = true)]
public sealed class FederatedCredentialTestCollection;

/// <summary>Federated identity credentials on user-assigned identities (issue #277).</summary>
[Collection(nameof(FederatedCredentialTests))]
public sealed class FederatedCredentialTests
{
    private sealed class App
    {
        public IDistributedApplicationBuilder Builder { get; } =
            DistributedApplication.CreateBuilder(["--publisher", "manifest", "--output-path", Path.GetTempPath()]);
        public IResourceBuilder<PulumiStackResource> Stack { get; }
        public IResourceBuilder<PulumiAzureUserAssignedIdentityResource> Identity { get; }

        public App()
        {
            Stack = Builder.AddPulumiStack("infra", "dev");
            Identity = Builder.AddPulumiAzureUserAssignedIdentity("ci", Builder.Rg("ci").WithPulumiStack(Stack)).WithPulumiStack(Stack);
        }

        public async Task<PulumiProgram> GenerateAsync()
        {
            var services = Builder.Services.BuildServiceProvider();
            var context = new PipelineStepContext
            {
                PipelineContext = new PipelineContext(new DistributedApplicationModel(Builder.Resources),
                    Builder.ExecutionContext, services, NullLogger.Instance, CancellationToken.None),
                ReportingStep = null!,
            };
            var program = new PulumiProgram();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            foreach (var c in Builder.Resources.OfType<IPulumiProgramContributor>().ToList())
                await c.ContributeAsync(program, context).WaitAsync(timeout.Token);
            program.Complete();
            Assert.Empty(SchemaCheck.Problems(program.ToYaml("test", "")));
            return program;
        }
    }

    private static Dictionary<string, object?> Map(object? value) => (Dictionary<string, object?>)value!;

    private static Dictionary<string, object?> Properties(PulumiProgram program, string name) =>
        Map(Map(program.Resources[$"ciFic_{name}"])["properties"]);

    private static string Audience(PulumiProgram program, string name) =>
        (string)Assert.Single((List<object?>)Properties(program, name)["audiences"]!)!;

    private sealed class CloudEnvironment : IDisposable
    {
        private readonly string? arm = Environment.GetEnvironmentVariable("ARM_ENVIRONMENT");
        private readonly string? azure = Environment.GetEnvironmentVariable("AZURE_ENVIRONMENT");

        public CloudEnvironment(string? armEnvironment = null, string? azureEnvironment = null)
        {
            Environment.SetEnvironmentVariable("ARM_ENVIRONMENT", armEnvironment);
            Environment.SetEnvironmentVariable("AZURE_ENVIRONMENT", azureEnvironment);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("ARM_ENVIRONMENT", arm);
            Environment.SetEnvironmentVariable("AZURE_ENVIRONMENT", azure);
        }
    }

    [Fact]
    public async Task ConfigureInfrastructure_changes_the_identity_and_the_resource_group()
    {
        var app = new App();
        app.Identity.ConfigureInfrastructure(infra => infra.GetResource("ci").Set("tags.purpose", "test"));
        app.Builder.CreateResourceBuilder(app.Identity.Resource.ResourceGroup!)
            .ConfigureInfrastructure(infra => infra.GetResource(app.Identity.Resource.ResourceGroup!.Id).Set("tags.purpose", "test"));

        var program = await app.GenerateAsync();

        foreach (var key in new[] { "ci", app.Identity.Resource.ResourceGroup!.Id })
        {
            Assert.Equal("test", Map(Map(Map(program.Resources[key])["properties"])["tags"])["purpose"]);
        }
    }

    [Fact]
    public async Task ConfigureInfrastructure_runs_on_an_existing_resource_group()
    {
        var app = new App();
        var ran = false;
        app.Builder.CreateResourceBuilder(app.Identity.Resource.ResourceGroup!)
            .AsExisting("made-before")
            .ConfigureInfrastructure(_ => ran = true);

        await app.GenerateAsync();

        Assert.True(ran);
    }

    [Fact]
    public async Task ConfigureInfrastructure_keeps_an_issuer_it_sets_over_a_deferred_one()
    {
        var app = new App();
        app.Identity.WithFederatedCredential("own", ReferenceExpression.Create($"{new PulumiOutputReference(app.Stack.Resource, "ciClientId")}"), ReferenceExpression.Create($"s"));
        app.Identity.ConfigureInfrastructure(infra => infra.GetResource("ciFic_own").Set("issuer", "https://set.example"));

        var program = await app.GenerateAsync();

        Assert.Equal("https://set.example", Properties(program, "own")["issuer"]);
    }

    [Fact]
    public async Task A_credential_is_a_child_of_the_identity_with_the_public_cloud_audience()
    {
        using var cloud = new CloudEnvironment();
        var app = new App();
        app.Identity.WithFederatedCredential("github", "https://issuer.example", "repo:o/r:ref:${x}");

        var program = await app.GenerateAsync();

        var credential = Map(program.Resources["ciFic_github"]);
        Assert.Equal("azure-native:managedidentity:FederatedIdentityCredential", credential["type"]);
        Assert.False(credential.ContainsKey("options"));
        var properties = Properties(program, "github");
        Assert.Equal("${ci.name}", properties["resourceName"]);
        Assert.Equal("github", properties["federatedIdentityCredentialResourceName"]);
        Assert.Equal("${ciRg.name}", properties["resourceGroupName"]);
        Assert.Equal("https://issuer.example", properties["issuer"]);
        Assert.Equal("repo:o/r:ref:$${x}", properties["subject"]);
        Assert.Equal("api://AzureADTokenExchange", Audience(program, "github"));
    }

    [Fact]
    public async Task A_literal_beside_an_output_of_the_stack_keeps_its_dollars()
    {
        var app = new App();
        app.Identity.WithFederatedCredential("github", ReferenceExpression.Create($"https://issuer.example"),
            ReferenceExpression.Create($"a$$b/{app.Identity.Resource.ClientId}"));

        var program = await app.GenerateAsync();

        Assert.StartsWith("a$$$b/${", (string)Properties(program, "github")["subject"]!);
    }

    [Fact]
    public async Task Several_credentials_are_chained()
    {
        var app = new App();
        app.Identity.WithFederatedCredential("one", "https://i", "a")
            .WithFederatedCredential("two", "https://i", "b", audience: "custom");

        var program = await app.GenerateAsync();

        var options = Map(Map(program.Resources["ciFic_two"])["options"]);
        Assert.Equal("${ciFic_one}", Assert.Single((List<object?>)options["dependsOn"]!));
        Assert.Equal("custom", Audience(program, "two"));
    }

    [Theory]
    [InlineData("public", "api://AzureADTokenExchange")]
    [InlineData("AzureCloud", "api://AzureADTokenExchange")]
    [InlineData("usgov", "api://AzureADTokenExchangeUSGov")]
    [InlineData("usgovernment", "api://AzureADTokenExchangeUSGov")]
    [InlineData("AzureUSGovernment", "api://AzureADTokenExchangeUSGov")]
    [InlineData("AzureUSGovernmentCloud", "api://AzureADTokenExchangeUSGov")]
    [InlineData("usgovernmentl4", "api://AzureADTokenExchangeUSGov")]
    [InlineData("china", "api://AzureADTokenExchangeChina")]
    [InlineData("AzureChinaCloud", "api://AzureADTokenExchangeChina")]
    public async Task The_default_audience_follows_the_provider_cloud(string cloud, string audience)
    {
        using var env = new CloudEnvironment();
        var app = new App();
        app.Stack.WithConfig("azure-native:environment", cloud);
        app.Identity.WithFederatedCredential("github", "https://i", "a");

        Assert.Equal(audience, Audience(await app.GenerateAsync(), "github"));
    }

    [Theory]
    [InlineData("ARM_ENVIRONMENT", "AzureUSGovernment", "api://AzureADTokenExchangeUSGov")]
    [InlineData("AZURE_ENVIRONMENT", "AzureChinaCloud", "api://AzureADTokenExchangeChina")]
    public async Task The_default_audience_follows_the_cloud_environment_variable(string variable, string cloud, string audience)
    {
        using var env = variable == "ARM_ENVIRONMENT"
            ? new CloudEnvironment(armEnvironment: cloud)
            : new CloudEnvironment(azureEnvironment: cloud);
        var app = new App();
        app.Identity.WithFederatedCredential("github", "https://i", "a");

        Assert.Equal(audience, Audience(await app.GenerateAsync(), "github"));
    }

    [Fact]
    public async Task Arm_environment_wins_over_azure_environment()
    {
        using var env = new CloudEnvironment(armEnvironment: "AzureUSGovernment", azureEnvironment: "AzureChinaCloud");
        var app = new App();
        app.Identity.WithFederatedCredential("github", "https://i", "a");

        Assert.Equal("api://AzureADTokenExchangeUSGov", Audience(await app.GenerateAsync(), "github"));
    }

    [Fact]
    public async Task An_unknown_cloud_requires_an_explicit_audience()
    {
        using var env = new CloudEnvironment();
        var app = new App();
        app.Stack.WithConfig("azure-native:environment", "usnat");
        app.Identity.WithFederatedCredential("github", "https://i", "a");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(app.GenerateAsync);

        Assert.Contains("explicit", error.Message);
    }

    [Fact]
    public async Task Parameters_and_expressions_are_resolved_and_secrets_stay_out_of_the_program()
    {
        var app = new App();
        app.Builder.Configuration["Parameters:issuer"] = "https://issuer.example";
        app.Builder.Configuration["Parameters:subject"] = "s3cret-subject";
        var issuer = app.Builder.AddParameter("issuer");
        var subject = app.Builder.AddParameter("subject", secret: true);
        app.Identity.WithFederatedCredential("params", issuer, subject)
            .WithFederatedCredential("composed",
                ReferenceExpression.Create($"{issuer}/v2"), ReferenceExpression.Create($"repo:{subject}"));

        var program = await app.GenerateAsync();

        Assert.Equal("https://issuer.example", Properties(program, "params")["issuer"]);
        Assert.Equal("https://issuer.example/v2", Properties(program, "composed")["issuer"]);
        foreach (var name in new[] { "params", "composed" })
            Assert.StartsWith("${aspireSecret", (string)Properties(program, name)["subject"]!);
        Assert.DoesNotContain("s3cret-subject", program.ToYaml("p", "d"));
    }

    [Fact]
    public async Task An_output_of_the_same_stack_becomes_an_expression()
    {
        var app = new App();
        var later = app.Builder.AddPulumiAzureUserAssignedIdentity("other", app.Builder.Rg("other")).WithPulumiStack(app.Stack);
        app.Identity.WithFederatedCredential("peer",
            ReferenceExpression.Create($"https://issuer.example/{later.Resource.ClientId}"),
            ReferenceExpression.Create($"{later.Resource.PrincipalId}"));

        var program = await app.GenerateAsync();

        Assert.Equal("https://issuer.example/${other.clientId}", Properties(program, "peer")["issuer"]);
        Assert.Equal("${other.principalId}", Properties(program, "peer")["subject"]);
    }

    [Fact]
    public async Task An_output_of_another_stack_is_rejected()
    {
        var app = new App();
        var other = app.Builder.AddPulumiStack("other-stack", "dev");
        var elsewhere = app.Builder.AddPulumiAzureUserAssignedIdentity("other", app.Builder.Rg("other").WithPulumiStack(other)).WithPulumiStack(other);
        app.Identity.WithPulumiStack(app.Stack).WithFederatedCredential("peer",
            ReferenceExpression.Create($"{elsewhere.Resource.ClientId}"), ReferenceExpression.Create($"s"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(app.GenerateAsync);

        Assert.Contains("another stack", error.Message);
    }

    [Fact]
    public async Task A_literal_dollar_before_an_output_is_rejected()
    {
        var app = new App();
        app.Identity.WithFederatedCredential("peer",
            ReferenceExpression.Create($"${app.Identity.Resource.ClientId}"), ReferenceExpression.Create($"s"));

        await Assert.ThrowsAsync<InvalidOperationException>(app.GenerateAsync);
    }

    [Fact]
    public async Task An_endpoint_of_the_app_model_is_rejected()
    {
        var app = new App();
        var api = app.Builder.AddContainer("api", "api").WithHttpEndpoint();
        app.Identity.WithFederatedCredential("peer",
            ReferenceExpression.Create($"{api.GetEndpoint("http")}"), ReferenceExpression.Create($"s"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(app.GenerateAsync);

        Assert.Contains("endpoint", error.Message);
    }

    [Fact]
    public async Task Publish_writes_the_credential_to_Pulumi_yaml()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
            {
                Args = ["--operation", "publish", "--step", "publish", "--output-path", dir],
            });
            builder.AddPulumiStack("infra", "dev");
            builder.AddPulumiAzureUserAssignedIdentity("ci", builder.Rg("ci"))
                .WithFederatedCredential("github", "https://issuer.example", "repo:o/r:ref:refs/heads/main");
            using var app = builder.Build();
            await app.RunAsync();

            var yaml = File.ReadAllText(Assert.Single(Directory.GetFiles(dir, "Pulumi.yaml", SearchOption.AllDirectories)));
            Assert.Contains("ciFic_github:", yaml);
            Assert.Contains("azure-native:managedidentity:FederatedIdentityCredential", yaml);
            Assert.Contains("\"repo:o/r:ref:refs/heads/main\"", yaml);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("has space")]
    public void An_invalid_name_is_rejected(string name) =>
        Assert.Throws<ArgumentException>(() => new App().Identity.WithFederatedCredential(name, "https://i", "s"));

    [Fact]
    public void A_duplicate_name_is_rejected()
    {
        var identity = new App().Identity.WithFederatedCredential("github", "https://i", "a");

        Assert.Throws<InvalidOperationException>(() => identity.WithFederatedCredential("GitHub", "https://i", "b"));
    }
}
