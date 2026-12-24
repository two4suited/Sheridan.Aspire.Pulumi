using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Eventing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.ApplicationInsights;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.ConnectorNamespace;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.EntraId;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Search;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Resources that are not bound with <c>WithPulumiStack</c>, and stacks that resolve to the same Pulumi stack.</summary>
public sealed class StackBindingTests
{
    private static readonly string ApiPath = TestProjects.Create("Binding.Api.csproj");

    private static IDistributedApplicationBuilder PublishBuilder(params string[] args) =>
        DistributedApplication.CreateBuilder(["--publisher", "manifest", "--output-path", Path.GetTempPath(), .. args]);

    private static async Task StartingAsync(IDistributedApplicationBuilder builder)
    {
        using var app = builder.Build();
        await builder.Eventing.PublishAsync(new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()));
    }

    [Fact]
    public async Task Quick_start_publishes_without_WithPulumiStack()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");
            var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", builder.Rg("aca-env"));
            var cosmos = builder.AddPulumiCosmosDB("cosmos", builder.Rg("cosmos"));
            cosmos.AddCosmosDatabase("appdb").AddContainer("items", "/id");
            builder.AddDotnetProject("api", ApiPath)
                .WithExternalHttpEndpoints()
                .WithComputeEnvironment(acaEnv)
                .WithReference(cosmos);
        });

        Assert.Contains("azure-native:app:ContainerApp", yaml);
    }

    [Fact]
    public async Task Unbound_resources_and_their_shared_resource_group_publish_in_a_single_stack_app()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            var aca = builder.AddPulumiAzureContainerAppEnvironment("aca-env", builder.Rg("aca-env"));
            var group = builder.AddPulumiAzureResourceGroup("shared");
            var vault = builder.AddPulumiAzureKeyVault("vault", group);
            var entra = builder.AddPulumiEntraId("entra");
            var insights = builder.AddPulumiApplicationInsights("insights", builder.Rg("insights"));
            builder.AddDotnetProject("api", ApiPath).WithComputeEnvironment(aca)
                .WithReference(vault).WithReference(entra).WithReference(insights);
        });

        Assert.Contains("resourceGroupName: \"${shared.name}\"", yaml);
    }

    [Fact]
    public async Task An_output_of_an_unbound_resource_can_be_interpolated()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            var aca = builder.AddPulumiAzureContainerAppEnvironment("aca-env", builder.Rg("aca-env"));
            var vault = builder.AddPulumiAzureKeyVault("vault", builder.Rg("vault"));
            builder.AddDotnetProject("api", ApiPath).WithComputeEnvironment(aca)
                .WithEnvironment("SECRET_URL", $"{vault.Resource.VaultUri}secrets/a");
        });

        Assert.Contains("azure-native:app:ContainerApp", yaml);
    }

    [Fact]
    public async Task Compute_environment_does_not_defer_a_variable_of_a_resource_that_was_never_bound()
    {
        var builder = PublishBuilder();
        var aca = builder.AddPulumiAzureContainerAppEnvironment("aca-env", builder.Rg("aca-env"));
        var vault = builder.AddPulumiAzureKeyVault("vault", builder.Rg("vault"));
        var api = builder.AddContainer("api", "nginx").WithEnvironment("SECRET_URL", $"{vault.Resource.VaultUri}secrets/a");

        await Assert.ThrowsAsync<PulumiStackNotBoundException>(() => aca.Resource.BuildEnvironmentAsync(
            api.Resource, builder.ExecutionContext, NullLogger.Instance, stack: null, new PulumiProgram(), [], CancellationToken.None));
    }

    [Fact]
    public void Spellings_of_one_file_backend_are_the_same_backend()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(PulumiBackend.Canonical("file://~"), PulumiBackend.Canonical(PulumiBackend.ToFileUrl(home) + "/"));
        Assert.Equal(PulumiBackend.Canonical("file://~/state"), PulumiBackend.Canonical(PulumiBackend.ToFileUrl(Path.Combine(home, "x", "..", "state"))));
        Assert.NotEqual(PulumiBackend.Canonical("file://~"), PulumiBackend.Canonical("file:///other"));
        Assert.Equal("s3://state", PulumiBackend.Canonical("s3://state/"));
    }

    [Fact]
    public async Task Unbound_resources_use_the_only_stack_once_the_app_starts()
    {
        var builder = PublishBuilder();
        var search = builder.AddPulumiAzureSearch("search", builder.Rg("search"));
        var storage = builder.AddPulumiAzureStorage("storage", builder.Rg("storage"));
        var early = search.Resource.Endpoint; // created before there is a stack

        Assert.Throws<PulumiStackNotBoundException>(() => early.Stack);
        var stack = builder.AddPulumiStack("my-app", "dev");
        await StartingAsync(builder);

        Assert.Same(stack.Resource, early.Stack);
        Assert.Same(stack.Resource, storage.Resource.BlobEndpoint.Stack);
        Assert.Equal("{my-app.outputs.searchEndpoint}", early.ValueExpression);
    }

    [Fact]
    public async Task An_explicit_binding_wins_and_is_picked_up_by_references_created_before_it()
    {
        var builder = PublishBuilder();
        var first = builder.AddPulumiStack("first", "a");
        var second = builder.AddPulumiStack("second", "b");
        var search = builder.AddPulumiAzureSearch("search", builder.Rg("search"));
        var reference = search.Resource.Endpoint;
        search.WithPulumiStack(second);
        await StartingAsync(builder);

        Assert.Same(second.Resource, reference.Stack);
        Assert.NotSame(first.Resource, reference.Stack);
    }

    [Fact]
    public void Connector_namespace_reference_can_be_added_before_the_stack_is_bound()
    {
        var builder = PublishBuilder();
        var connection = builder.AddPulumiConnectorNamespace("connectors", builder.Rg("connectors")).AddConnection("office", "office365");
        var api = builder.AddContainer("api", "nginx");

        Assert.Null(Record.Exception(() => api.WithReference(connection)));
    }

    [Fact]
    public async Task Unbound_resource_with_several_stacks_fails_with_a_hint_instead_of_dropping_the_variable()
    {
        var (_, error) = await PublishRunner.PublishAsync(builder =>
        {
            var stack = builder.AddPulumiStack("one", "dev");
            builder.AddPulumiStack("two", "dev");
            var aca = builder.AddPulumiAzureContainerAppEnvironment("aca-env", builder.Rg("aca-env")).WithPulumiStack(stack);
            var search = builder.AddPulumiAzureSearch("search", builder.Rg("search"));
            builder.AddDotnetProject("api", ApiPath).WithComputeEnvironment(aca).WithReference(search);
        });

        Assert.NotNull(error);
        Assert.Contains("'search' has not been bound to a Pulumi stack yet; call WithPulumiStack()", error.ToString());
        Assert.DoesNotContain("Sequence contains more than one", error.ToString());
    }

    private static void SharedProject(IDistributedApplicationBuilder builder)
    {
        var identity = builder.AddPulumiStack("identity", "identity-dev").WithProjectName("my-app").WithOrganization("my-org");
        var azure = builder.AddPulumiStack("azure", "azure-dev").WithProjectName("my-app").WithOrganization("my-org");
        builder.AddPulumiAzureUserAssignedIdentity("id", builder.Rg("id")).WithPulumiStack(identity);
        builder.AddPulumiAzureStorage("storage", builder.Rg("storage")).WithPulumiStack(azure);
    }

    [Fact]
    public async Task Stack_override_that_makes_two_stacks_the_same_fails_before_anything_is_generated()
    {
        var (yaml, error) = await PublishRunner.PublishAsync(SharedProject, "--Pulumi:Stack=qa");

        Assert.NotNull(error);
        Assert.Contains("both resolve to stack 'qa' of project 'my-app'", error.ToString());
        Assert.Contains("Pulumi:Stacks:identity", error.ToString());
        Assert.Empty(yaml);
    }

    [Fact]
    public async Task Stacks_that_share_a_project_can_be_overridden_one_by_one()
    {
        await PublishRunner.YamlAsync(SharedProject);
        await PublishRunner.YamlAsync(SharedProject, "--Pulumi:Stacks:identity=identity-qa", "--Pulumi:Stacks:azure=azure-qa");

        var builder = PublishBuilder("--Pulumi:Stack=qa", "--Pulumi:Stacks:identity=identity-qa");
        Assert.Equal("identity-qa", builder.AddPulumiStack("identity", "identity-dev").Resource.StackName);
        Assert.Equal("qa", builder.AddPulumiStack("azure", "azure-dev").Resource.StackName);
    }

    [Theory]
    [InlineData("a", "a", "org", "org", null, null, true)]
    [InlineData("a", "b", "org", "org", null, null, false)]
    [InlineData("a", "a", "org", "other", null, null, false)]
    [InlineData("a", "a", "org", null, null, null, true)] // the default organization can be "org"
    [InlineData("a", "a", "org", "other", "/tmp/state", "/tmp/state", true)] // a self-managed backend has no organizations
    [InlineData("a", "a", "org", "org", "/tmp/state", "/tmp/other", false)]
    public void Stacks_are_the_same_when_backend_organization_project_and_stack_name_match(
        string project1, string project2, string? org1, string? org2, string? backend1, string? backend2, bool same)
    {
        var builder = PublishBuilder();
        var s1 = builder.AddPulumiStack("s1", "dev").WithProjectName(project1);
        var s2 = builder.AddPulumiStack("s2", "dev").WithProjectName(project2);
        s1.Resource.Organization = org1;
        s2.Resource.Organization = org2;
        // An explicit URL, so the result doesn't depend on the backend this machine is logged in to.
        s1.Resource.LocalBackendUrl = backend1 is null ? "https://api.pulumi.com" : PulumiBackend.ToFileUrl(backend1);
        s2.Resource.LocalBackendUrl = backend2 is null ? "https://api.pulumi.com" : PulumiBackend.ToFileUrl(backend2);
        using var app = builder.Build();
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();

        var error = Record.Exception(() => PulumiStackBinding.EnsureUnique(model, s1.Resource));

        Assert.Equal(same, error is not null);
    }
}
