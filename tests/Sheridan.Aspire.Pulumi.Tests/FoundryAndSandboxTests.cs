using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Azure.AI.Projects;
using Azure.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Foundry;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Sandboxes;
using Sheridan.Aspire.Pulumi.Azure.Search;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Foundry connections and toolboxes, sandbox roles, and endpoints that are read from outside their compute environment.</summary>
public sealed class FoundryAndSandboxTests
{
    private static readonly string ApiPath = TestProjects.Create("Foundry.Api.csproj");

    /// <summary>Publishes a model and runs <paramref name="check"/> in a pipeline step, where the deployment targets are known.</summary>
    private static async Task<string> PublishAsync(Action<IDistributedApplicationBuilder> model, Func<PipelineStepContext, Task> check, params (string Step, string DependsOn)[] order)
    {
        IReadOnlyList<PipelineStep> steps = [];
        var ran = false;
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            model(builder);
            builder.Pipeline.AddPipelineConfiguration(ctx => { steps = ctx.Steps; return Task.CompletedTask; });
            builder.Pipeline.AddStep("check", async ctx => { await check(ctx); ran = true; },
                dependsOn: WellKnownPipelineSteps.BeforeStart, requiredBy: WellKnownPipelineSteps.Publish);
        });
        Assert.True(ran);
        foreach (var (step, dependsOn) in order) Assert.Contains(dependsOn, steps.Single(s => s.Name == step).DependsOnSteps);
        return string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task Projects_share_the_one_key_vault_connection_of_the_account()
    {
        var yaml = await PublishAsync(builder =>
        {
            var vault = builder.AddPulumiAzureKeyVault("vault", builder.Rg("vault"));
            var foundry = builder.AddPulumiFoundry("foundry", builder.Rg("foundry"));
            foundry.AddProject("one").WithKeyVault(vault);
            foundry.AddProject("two").WithKeyVault(vault);
        }, _ => Task.CompletedTask);

        Assert.Equal(1, yaml.Split("authType: AccountManagedIdentity").Length - 1);
        Assert.Equal(1, yaml.Split("foundryAccountSecretsOfficer: type:").Length - 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_key_vault_connection_has_the_update_retried_until_the_vault_role_takes_effect(bool withKeyVault)
    {
        IResourceBuilder<FoundryResource> foundry = null!;
        var program = new PulumiProgram();
        await PublishAsync(builder =>
        {
            var vault = builder.AddPulumiAzureKeyVault("vault", builder.Rg("vault"));
            foundry = builder.AddPulumiFoundry("foundry", builder.Rg("foundry"));
            var project = foundry.AddProject("one");
            if (withKeyVault) project.WithKeyVault(vault);
        }, ctx => ((IPulumiProgramContributor)foundry.Resource).ContributeAsync(program, ctx));

        Assert.Equal(withKeyVault ? ["Foundry could not access your Azure Key Vault"] : [], program.TransientErrors);
    }

    [Theory]
    // Output of the failed update, how often it fails, how often it is then run.
    [InlineData("error: Failed to add secrets: Foundry could not access your Azure Key Vault", 2, 3)]
    [InlineData("error: Foundry could not access your Azure Key Vault", 100, PulumiCli.MaxUpRetries + 1)]
    [InlineData("error: something else", 100, 1)]
    public async Task An_update_is_run_again_only_for_a_transient_error_and_not_forever(string output, int failures, int runs)
    {
        var count = 0;
        var update = PulumiCli.RetryUpAsync(line =>
        {
            if (++count > failures) return Task.CompletedTask;
            line(output);
            throw new InvalidOperationException("'pulumi up' failed");
        }, ["Foundry could not access your Azure Key Vault"], NullLogger.Instance, CancellationToken.None, TimeSpan.Zero);

        if (failures < runs) await update;
        else await Assert.ThrowsAsync<InvalidOperationException>(() => update);
        Assert.Equal(runs, count);
    }

    [Theory]
    // Output of the failed destroy, how often it fails, how often it is then run.
    [InlineData("error: Removing credential with error: Directory_ConcurrencyViolation: retry", 2, 3)]
    [InlineData("error: deleting Application IdentifierUri: Request_ResourceNotFound", 100, PulumiCli.MaxDestroyRetries + 1)]
    [InlineData("error: something else", 100, 1)]
    public async Task A_destroy_is_run_again_only_for_a_transient_error_and_not_forever(string output, int failures, int runs)
    {
        var count = 0;
        var destroy = PulumiCli.RetryDestroyAsync(line =>
        {
            if (++count > failures) return Task.CompletedTask;
            line(output);
            throw new InvalidOperationException("'pulumi destroy' failed");
        }, NullLogger.Instance, CancellationToken.None, TimeSpan.Zero);

        if (failures < runs) await destroy;
        else await Assert.ThrowsAsync<InvalidOperationException>(() => destroy);
        Assert.Equal(runs, count);
    }

    [Fact]
    public async Task An_existing_account_gets_no_capability_host()
    {
        var yaml = await PublishAsync(builder =>
        {
            var foundry = builder.AddPulumiFoundry("foundry", builder.Rg("foundry").AsExisting("rg")).AsExisting("account", null);
            foundry.AddDeployment("chat", "gpt-5.4-mini", "2026-03-17", "OpenAI");
        }, _ => Task.CompletedTask);

        Assert.Contains("azure-native:cognitiveservices:Deployment", yaml);
        Assert.DoesNotContain("AccountCapabilityHost", yaml);
    }

    [Fact]
    public async Task Tools_and_toolboxes_share_the_connection_to_a_resource()
    {
        var yaml = await PublishAsync(builder =>
        {
            var search = builder.AddPulumiAzureSearch("search", builder.Rg("search"));
            var foundry = builder.AddPulumiFoundry("foundry", builder.Rg("foundry"));
            var project = foundry.AddProject("p");
            project.AddAISearchTool("t1", "one").WithReference(search);
            project.AddAISearchTool("t2", "two").WithReference(search);
            project.AddToolbox("box").WithAISearchTool("s", search, "idx");
            var connection = project.AddConnection(search).Resource;
            Assert.Same(connection, Assert.Single(project.Resource.Connections));
            Assert.NotSame(connection, foundry.AddProject("other").AddConnection(search).Resource);
        }, _ => Task.CompletedTask);

        Assert.Equal(2, yaml.Split("category: CognitiveSearch").Length - 1);
    }

    // The provision step runs no 'pulumi up' for a stack without compute resources, so the outputs only exist after the deploy step.
    [Fact]
    public async Task Agents_and_toolboxes_are_deployed_after_pulumi_up()
    {
        await PublishAsync(builder =>
        {
            var project = builder.AddPulumiFoundry("foundry", builder.Rg("foundry")).AddProject("p");
            project.AddPromptAgent("agent", project.AddModelDeployment("chat", "gpt-4o", "2024-11-20", "OpenAI"));
            project.AddToolbox("box").WithWebSearchTool("web");
        }, _ => Task.CompletedTask,
        ("deploy-agent", "pulumi-deploy-my-app"), ("deploy-box", "pulumi-deploy-my-app"));
    }

    [Fact]
    public async Task An_mcp_server_is_read_from_the_environment_it_is_deployed_to()
    {
        IResourceBuilder<FoundryToolboxResource> toolbox = null!, internalServer = null!;
        await PublishAsync(builder =>
        {
            var web = builder.AddPulumiAzureAppServiceEnvironment("web", builder.Rg("web"));
            var project = builder.AddPulumiFoundry("foundry", builder.Rg("foundry")).AddProject("p");
            var mcp = builder.AddProject("mcp", ApiPath).WithHttpsEndpoint(name: "secure").WithExternalHttpEndpoints().WithComputeEnvironment(web);
            var hidden = builder.AddProject("hidden", ApiPath).WithHttpsEndpoint(name: "secure").WithComputeEnvironment(web);
            toolbox = project.AddToolbox("box").WithMcpTool("docs", mcp.GetEndpoint("secure"))
                .WithMcpTool("path", ReferenceExpression.Create($"{mcp.GetEndpoint("secure")}/mcp"));
            internalServer = project.AddToolbox("hidden-box").WithMcpTool("docs", hidden.GetEndpoint("secure"));
        }, async ctx =>
        {
            foreach (var (tool, suffix) in toolbox.Resource.Tools.Zip(["/", "/mcp"]))
            {
                var json = ModelReaderWriter.Write(await tool.ResolveAsync(ctx.CancellationToken)).ToString();
                Assert.Matches($"\"server_url\":\"https://[a-z0-9-]*mcp[a-z0-9-]*\\.azurewebsites\\.net{suffix}\"", json);
            }
            var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await internalServer.Resource.Tools[0].ResolveAsync(ctx.CancellationToken));
            Assert.Contains("WithExternalHttpEndpoints", error.Message);
        }, ("deploy-box", "pulumi-deploy-my-app"));
    }

    [Fact]
    public async Task Container_apps_environments_express_endpoints_for_other_environments()
    {
        IResourceBuilder<AzureContainerAppEnvironmentResource> env = null!;
        IResourceBuilder<ProjectResource> api = null!, back = null!;
        await PublishAsync(builder =>
        {
            env = builder.AddPulumiAzureContainerAppEnvironment("env", builder.Rg("env"));
            api = builder.AddProject("api", ApiPath).WithHttpEndpoint(name: "web").WithExternalHttpEndpoints();
            back = builder.AddProject("back", ApiPath).WithHttpEndpoint(name: "web").WithEndpoint(name: "tcp", port: 9000, targetPort: 9001);
        }, _ =>
        {
            string Value(IResourceBuilder<ProjectResource> r, string endpoint, EndpointProperty property)
            {
                var e = env.Resource.GetEndpointPropertyExpression(r.GetEndpoint(endpoint).Property(property));
                return string.Format(e.Format, e.ValueProviders.Select(p => (object)((PulumiOutputReference)p).OutputName).ToArray());
            }
            Assert.Equal("https://api.envDefaultDomain", Value(api, "web", EndpointProperty.Url));
            Assert.Equal("api.envDefaultDomain:443", Value(api, "web", EndpointProperty.HostAndPort));
            Assert.Equal("443", Value(api, "web", EndpointProperty.Port));
            Assert.Equal("back.internal.envDefaultDomain", Value(back, "web", EndpointProperty.Host));
            Assert.Equal("tcp://back:9000", Value(back, "tcp", EndpointProperty.Url));
            Assert.Throws<InvalidOperationException>(() => Value(api, "missing", EndpointProperty.Url));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Sandbox_arguments_can_read_endpoints_of_the_group_and_of_other_environments()
    {
        IResourceBuilder<AzureSandboxGroupResource> group = null!;
        IResourceBuilder<ContainerResource> app = null!, lost = null!;
        await PublishAsync(builder =>
        {
            group = builder.AddPulumiSandboxGroup("boxes", builder.Rg("boxes"));
            var web = builder.AddPulumiAzureAppServiceEnvironment("web", builder.Rg("web"));
            var site = builder.AddProject("site", ApiPath).WithHttpEndpoint(name: "http").WithExternalHttpEndpoints().WithComputeEnvironment(web);
            var other = builder.AddContainer("other", "nginx").WithHttpEndpoint(targetPort: 80, name: "http").WithComputeEnvironment(group);
            var nowhere = builder.CreateResourceBuilder(new ContainerResource("nowhere")).WithHttpEndpoint(targetPort: 80, name: "http");
            app = builder.AddContainer("app", "nginx").WithArgs(site.GetEndpoint("http"), other.GetEndpoint("http"),
                new ConnectionStringReference(builder.AddConnectionString("both", ReferenceExpression.Create($"Site={site.GetEndpoint("http")};Other={other.GetEndpoint("http")}")).Resource, optional: false)).WithComputeEnvironment(group);
            lost = builder.AddContainer("lost", "nginx").WithArgs(nowhere.GetEndpoint("http")).WithComputeEnvironment(group);
        }, async ctx =>
        {
            group.Resource.DeployedPorts["other"] = [new SandboxPortInfo("http", 80, "https://other.example.com")];
            var resolved = await AzureSandboxDeployment.ResolveImageMetadataAsync(ctx, null!, group.Resource, app.Resource, "nginx");
            Assert.Matches("^https://[a-z0-9-]*site[a-z0-9-]*\\.azurewebsites\\.net$", resolved.Metadata.Command[0]);
            Assert.Equal("https://other.example.com", resolved.Metadata.Command[1]);
            Assert.Equal($"Site={resolved.Metadata.Command[0]};Other=https://other.example.com", resolved.Metadata.Command[2]);
            Assert.Equal(2, resolved.EgressHosts.Count);

            var error = await Assert.ThrowsAsync<NotSupportedException>(() =>
                AzureSandboxDeployment.ResolveImageMetadataAsync(ctx, null!, group.Resource, lost.Resource, "nginx"));
            Assert.Contains("not deployed to a compute environment", error.Message);
        }, ("sandbox-deploy-app", "sandbox-deploy-other"), ("sandbox-deploy-app", "pulumi-deploy-my-app"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sandbox_url_of_an_endpoint_that_is_not_external_fails_before_the_deploy(bool external)
    {
        IResourceBuilder<AzureSandboxGroupResource> group = null!;
        await PublishAsync(builder =>
        {
            group = builder.AddPulumiSandboxGroup("boxes", builder.Rg("boxes"));
            var api = builder.AddContainer("api", "nginx").WithHttpEndpoint(targetPort: 80, name: "http").WithComputeEnvironment(group);
            if (external) api.WithExternalHttpEndpoints();
            builder.AddContainer("app", "nginx").WithEnvironment("API", api.GetEndpoint("http")).WithComputeEnvironment(group);
        }, async ctx =>
        {
            if (external)
            {
                await AzureSandboxDeployment.ValidateReferencesAsync(ctx, group.Resource);
                return;
            }

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => AzureSandboxDeployment.ValidateReferencesAsync(ctx, group.Resource));
            Assert.Contains("Endpoint 'http' on resource 'api' is not exposed", error.Message);
        }, ("pulumi-provision-my-app", "sandbox-validate-boxes"));
    }

    [Fact]
    public async Task A_sandbox_url_in_a_branch_of_a_condition_is_not_checked_before_the_deploy()
    {
        IResourceBuilder<AzureSandboxGroupResource> group = null!;
        await PublishAsync(builder =>
        {
            group = builder.AddPulumiSandboxGroup("boxes", builder.Rg("boxes"));
            var api = builder.AddContainer("api", "nginx").WithHttpEndpoint(targetPort: 80, name: "http").WithComputeEnvironment(group);
            var flag = builder.AddParameter("flag", "false");
            builder.AddContainer("app", "nginx").WithEnvironment("API", ReferenceExpression.CreateConditional(flag.Resource, "true",
                ReferenceExpression.Create($"{api.GetEndpoint("http")}"), ReferenceExpression.Create($"off"))).WithComputeEnvironment(group);
        }, ctx => AzureSandboxDeployment.ValidateReferencesAsync(ctx, group.Resource));
    }

    [Fact]
    public async Task The_identity_of_a_sandbox_gets_the_roles_of_the_resources_it_references()
    {
        var yaml = await PublishAsync(builder =>
        {
            builder.AddPulumiSandboxGroup("boxes", builder.Rg("boxes")).WithSystemAssignedIdentity();
            var vault = builder.AddPulumiAzureKeyVault("vault", builder.Rg("vault"));
            var blobs = builder.AddPulumiAzureStorage("storage", builder.Rg("storage")).AddBlobs("blobs");
            var identity = builder.AddPulumiAzureUserAssignedIdentity("worker", builder.Rg("worker"));
            builder.AddContainer("with", "nginx").WithReference(vault).WithReference(blobs).WithSandboxIdentity(identity);
            builder.AddContainer("without", "nginx").WithReference(vault);
        }, _ => Task.CompletedTask);

        Assert.Equal(1, yaml.Split("scope: ${vault.id}").Length - 1);
        Assert.Contains("vaultworkerKeyVaultAdministrator: type: azure-native:authorization:RoleAssignment", yaml);
        Assert.Contains("storageworker", yaml);
        Assert.Contains("principalId: ${worker.principalId}", yaml);
    }

    [Fact]
    public async Task A_sandbox_identity_gets_no_roles_in_another_stack()
    {
        var (yaml, error) = await PublishRunner.PublishAsync(builder =>
        {
            var one = builder.AddPulumiStack("one", "dev");
            var two = builder.AddPulumiStack("two", "dev");
            builder.AddPulumiSandboxGroup("boxes", builder.Rg("boxes")).WithPulumiStack(one);
            var identity = builder.AddPulumiAzureUserAssignedIdentity("worker", builder.Rg("worker")).WithPulumiStack(one);
            var vault = builder.AddPulumiAzureKeyVault("vault", builder.Rg("vault")).WithPulumiStack(two);
            builder.AddContainer("app", "nginx").WithReference(vault).WithSandboxIdentity(identity);
        });

        Assert.Null(error);
        Assert.DoesNotContain("${worker.principalId}", yaml.Replace("workerPrincipalId\": \"${worker.principalId}", "").Replace("workerPrincipalId: \"${worker.principalId}", ""));
    }

    [Fact]
    public async Task A_toolbox_waits_for_the_project_endpoint()
    {
        const string NotReady = """{"error":{"code":"NotFound","message":"The project does not exist"}}""";
        const string NoToolbox = """{"error":{"code":"NotFound","message":"Toolbox box was not found"}}""";
        const string Version = """{"id":"1","name":"box","version":"1","created_at":1,"metadata":{},"tools":[]}""";
        const string Record = """{"id":"1","name":"box","default_version":"1"}""";
        var service = new Service((HttpStatusCode.NotFound, NotReady), (HttpStatusCode.NotFound, NoToolbox),
            (HttpStatusCode.NotFound, NotReady), (HttpStatusCode.OK, Version), (HttpStatusCode.NotFound, NotReady), (HttpStatusCode.OK, Record));
        var options = new AIProjectClientOptions { Transport = new HttpClientPipelineTransport(new HttpClient(service)), RetryPolicy = new ClientRetryPolicy(0) };
        var client = new AIProjectClient(new Uri("https://example.com/api/projects/p"), new Credential(), options);
        var toolbox = new FoundryToolboxResource("box", new FoundryProjectResource("p", new FoundryResource("foundry")));
        toolbox.AddTool(new FoundryToolboxWebSearchToolDefinition("web", null));

        var (version, action) = await toolbox.DeployAsync(client, NullLogger.Instance, CancellationToken.None, TimeSpan.FromMilliseconds(1));

        Assert.Equal(("1", "CreatedAndPromoted"), (version, action));
        Assert.Equal(["GET", "GET", "POST", "POST"], service.Methods[..4]);
        Assert.Equal(6, service.Methods.Count);
    }

    [Fact]
    public async Task A_toolbox_waits_about_five_minutes_for_the_project_endpoint_but_not_for_other_errors()
    {
        const string NotReady = """{"error":{"code":"NotFound","message":"The project does not exist"}}""";
        const string Forbidden = """{"error":{"code":"Forbidden","message":"no access"}}""";
        Assert.True(FoundryProjectReadiness.MaxRetryAttempts * FoundryProjectReadiness.DefaultDelay >= TimeSpan.FromMinutes(5));

        async Task<(int Status, int Calls)> FailAsync(HttpStatusCode status, string body)
        {
            var service = new Service([.. Enumerable.Repeat((status, body), FoundryProjectReadiness.MaxRetryAttempts + 1)]);
            var options = new AIProjectClientOptions { Transport = new HttpClientPipelineTransport(new HttpClient(service)), RetryPolicy = new ClientRetryPolicy(0) };
            var client = new AIProjectClient(new Uri("https://example.com/api/projects/p"), new Credential(), options);
            var toolbox = new FoundryToolboxResource("box", new FoundryProjectResource("p", new FoundryResource("foundry")));
            toolbox.AddTool(new FoundryToolboxWebSearchToolDefinition("web", null));

            var error = await Assert.ThrowsAsync<ClientResultException>(() => toolbox.DeployAsync(client, NullLogger.Instance, CancellationToken.None, TimeSpan.Zero));
            return (error.Status, service.Methods.Count);
        }

        Assert.Equal((404, FoundryProjectReadiness.MaxRetryAttempts + 1), await FailAsync(HttpStatusCode.NotFound, NotReady));
        Assert.Equal((403, 1), await FailAsync(HttpStatusCode.Forbidden, Forbidden));
    }

    private sealed class Service(params (HttpStatusCode Status, string Body)[] responses) : HttpMessageHandler
    {
        public List<string> Methods { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = responses[Methods.Count];
            Methods.Add(request.Method.Method);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class Credential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => new("t", DateTimeOffset.MaxValue);
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => new(GetToken(requestContext, cancellationToken));
    }
}
