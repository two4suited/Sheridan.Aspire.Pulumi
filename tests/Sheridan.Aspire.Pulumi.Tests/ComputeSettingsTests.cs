using System.Diagnostics;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Logging.Abstractions;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Functions;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Sheridan.Aspire.Pulumi.Azure.OperationalInsights;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Probes, replicas, endpoint references, resource groups and unresolved settings of deployed compute resources.</summary>
public sealed class ComputeSettingsTests
{
    [Fact]
    public void An_aks_system_node_pool_needs_a_node_and_a_user_pool_does_not()
    {
        var aks = DistributedApplication.CreateBuilder().AddPulumiKubernetes("aks");

        Assert.Throws<ArgumentOutOfRangeException>("minCount", () => aks.WithSystemNodePool(minCount: 0));
        aks.AddNodePool("batch", minCount: 0);
    }

    private static readonly string ApiPath = TestProjects.Create("Settings.Api.csproj");
    private static readonly string WebPath = TestProjects.Create("Settings.Web.csproj");

    private static void AddEnvironment(IDistributedApplicationBuilder builder, string kind)
    {
        builder.AddPulumiStack("my-app", "dev");
        if (kind == "aca") builder.AddPulumiAzureContainerAppEnvironment("env");
        else if (kind == "appservice") builder.AddPulumiAzureAppServiceEnvironment("env").WithDashboard(false);
        else builder.AddPulumiKubernetes("env");
    }

    // The writer puts one key or list item on a line, so whitespace says nothing the tests need.
    private static string Flat(string yaml) => string.Join(' ', yaml.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public async Task App_service_keeps_the_application_insights_an_app_sets_itself()
    {
        var yaml = Flat(await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("app", "dev");
            builder.AddPulumiAzureAppServiceEnvironment("env").WithDashboard(false).WithAzureApplicationInsights();
            builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint().WithExternalHttpEndpoints()
                .WithEnvironment("APPLICATIONINSIGHTS_CONNECTION_STRING", "mine");
        }));

        Assert.Equal(1, yaml.Split("APPLICATIONINSIGHTS_CONNECTION_STRING").Length - 1);
    }

    [Fact]
    public async Task Container_app_gets_its_probes_and_replicas()
    {
        var yaml = Flat(await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, "aca");
            builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint(targetPort: 5000).WithReplicas(3)
                .WithHttpProbe(ProbeType.Liveness, "/alive", initialDelaySeconds: 7, endpointName: "http")
                .WithHttpProbe(ProbeType.Readiness, "/health", endpointName: "http");
        }));

        Assert.Contains("type: \"Liveness\"", yaml);
        Assert.Contains("type: \"Readiness\"", yaml);
        Assert.Contains("httpGet: path: \"/alive\" port: 5000 scheme: \"HTTP\" initialDelaySeconds: 7", yaml);
        Assert.Contains("scale: minReplicas: 3 maxReplicas: 3", yaml);
    }

    [Fact]
    public async Task Aks_workload_gets_its_probes()
    {
        var yaml = Flat(await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, "aks");
            builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint()
                .WithHttpProbe(ProbeType.Startup, "/start", endpointName: "http")
                .WithHttpProbe(ProbeType.Readiness, "/health", endpointName: "http");
        }));

        Assert.Contains("startupProbe: httpGet: path: \"/start\" port: 8080", yaml);
        Assert.Contains("readinessProbe: httpGet: path: \"/health\" port: 8080", yaml);
        Assert.DoesNotContain("livenessProbe", yaml);
    }

    [Theory]
    [InlineData("aca", "8080 scheme: \"HTTP\"", "8443 scheme: \"HTTPS\"")]
    [InlineData("aks", "8080 scheme: \"HTTP\"", "8443 scheme: \"HTTPS\"")]
    public async Task Probe_through_the_https_endpoint_reaches_a_port_that_is_served(string kind, string project, string container)
    {
        var yaml = Flat(await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, kind);
            // Without an endpoint name Aspire picks the https endpoint.
            builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint(targetPort: 8080).WithHttpsEndpoint(targetPort: 8443)
                .WithHttpProbe(ProbeType.Liveness, "/project");
            builder.AddContainer("tls", "tls").WithHttpEndpoint(targetPort: 8080).WithHttpsEndpoint(targetPort: 8443)
                .WithHttpProbe(ProbeType.Liveness, "/container");
        }));

        Assert.Contains($"path: \"/project\" port: {project}", yaml);
        Assert.Contains($"path: \"/container\" port: {container}", yaml);
    }

    [Theory]
    [InlineData("aca", "name: \"HTTP_PORTS\" value: \"8080;8081\"")]
    [InlineData("aks", "HTTP_PORTS: \"8080;8081\"")]
    public async Task Every_http_port_of_a_project_is_served_and_can_be_probed(string kind, string ports)
    {
        var yaml = Flat(await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, kind);
            builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint(targetPort: 8080).WithHttpEndpoint(targetPort: 8081, name: "management")
                .WithHttpProbe(ProbeType.Liveness, "/management", endpointName: "management");
            builder.AddContainer("shared", "shared").WithHttpEndpoint(targetPort: 9000).WithHttpsEndpoint(targetPort: 9000)
                .WithHttpProbe(ProbeType.Liveness, "/shared");
        }));

        Assert.Contains(ports, yaml);
        Assert.Contains("path: \"/management\" port: 8081 scheme: \"HTTP\"", yaml);
        Assert.Contains("path: \"/shared\" port: 9000 scheme: \"HTTP\"", yaml);
    }

    [Theory]
    [InlineData("aca")]
    [InlineData("aks")]
    [InlineData("appservice")]
    public async Task Only_the_used_branch_of_a_conditional_needs_an_address(string kind)
    {
        var yaml = Flat(await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, kind);
            var other = builder.AddPulumiAzureContainerAppEnvironment("other");
            var remote = builder.AddContainer("remote", "remote").WithEndpoint(targetPort: 80, scheme: "tcp", name: "tcp").WithComputeEnvironment(other);
            var flag = builder.AddParameter("flag", "no");
            var choice = ReferenceExpression.CreateConditional(flag.Resource, "yes",
                ReferenceExpression.Create($"{remote.GetEndpoint("tcp")}"), ReferenceExpression.Create($"plain"));
            builder.AddContainer("web", "web").WithComputeEnvironment(builder.CreateResourceBuilder(
                    builder.Resources.OfType<IComputeEnvironmentResource>().Single(e => e.Name == "env")))
                .WithEnvironment("CHOICE", choice)
                .WithEnvironment("NESTED", ReferenceExpression.Create($"<{choice}>"))
                .WithEnvironment(c => c.EnvironmentVariables["WRAPPED"] = new Wrapper(remote.GetEndpoint("tcp")));
            builder.Resources.OfType<PulumiStackResource>().Single().InfrastructureProvisioned = true;
        }));

        Assert.Matches("CHOICE\"?:? (value: )?\"plain\"", yaml);
        Assert.Contains("<plain>", yaml);
        Assert.DoesNotContain("WRAPPED", yaml);
    }

    /// <summary>A value provider this library doesn't know, around an endpoint.</summary>
    private sealed class Wrapper(EndpointReference endpoint) : IValueProvider, IManifestExpressionProvider, IValueWithReferences
    {
        public string ValueExpression => "{wrapped}";
        public IEnumerable<object> References => [endpoint];
        public ValueTask<string?> GetValueAsync(CancellationToken cancellationToken = default) => endpoint.GetValueAsync(cancellationToken);
    }

    [Fact]
    public async Task App_service_uses_the_liveness_probe_as_its_health_check()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, "appservice");
            builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint()
                .WithHttpProbe(ProbeType.Readiness, "/health", endpointName: "http")
                .WithHttpProbe(ProbeType.Liveness, "/alive", endpointName: "http");
        });

        Assert.Contains("healthCheckPath: \"/alive\"", yaml);
    }

    [Fact]
    public async Task App_service_references_follow_the_unique_names_of_the_sites()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, "appservice");
            foreach (var stack in builder.Resources.OfType<PulumiStackResource>())
                builder.CreateResourceBuilder(stack).WithUniqueNames("Contoso");
            var api = builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint();
            builder.AddDotnetProject("web", WebPath).WithHttpEndpoint().WithReference(api);
        });

        var site = System.Text.RegularExpressions.Regex.Match(yaml, "name: \"(my-app-api-dev-[0-9a-f]{6})\"").Groups[1].Value;
        Assert.NotEmpty(site);
        Assert.Contains($"https://{site}.azurewebsites.net", yaml);
    }

    [Fact]
    public async Task App_service_references_resolve_to_the_host_names_of_the_sites()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, "appservice");
            var api = builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint().WithHttpsEndpoint();
            var web = builder.AddDotnetProject("web", WebPath).WithHttpEndpoint().WithReference(api)
                .WithEnvironment("API_HOST", api.GetEndpoint("http").Property(EndpointProperty.Host))
                .WithEnvironment("API_PORT", api.GetEndpoint("http").Property(EndpointProperty.Port))
                .WithEnvironment("API_HEALTH", ReferenceExpression.Create($"{api.GetEndpoint("http")}/health"));
            web.WithEnvironment("SELF", web.GetEndpoint("http"));
            // Both directions: the values must not make the sites depend on each other.
            api.WithEnvironment("CORS_ORIGIN", web.GetEndpoint("http"));
        });
        var settings = Flat(yaml);

        Assert.Contains("name: \"my-app-api-dev\"", yaml);
        foreach (var name in new[] { "services__api__http__0", "services__api__https__0" })
            Assert.Contains($"name: \"{name}\" value: \"https://my-app-api-dev.azurewebsites.net\"", settings);
        Assert.Contains("name: \"API_HOST\" value: \"my-app-api-dev.azurewebsites.net\"", settings);
        Assert.Contains("name: \"API_PORT\" value: \"443\"", settings);
        Assert.Contains("name: \"API_HEALTH\" value: \"https://my-app-api-dev.azurewebsites.net/health\"", settings);
        Assert.Contains("name: \"SELF\" value: \"https://my-app-web-dev.azurewebsites.net\"", settings);
        Assert.Contains("name: \"CORS_ORIGIN\" value: \"https://my-app-web-dev.azurewebsites.net\"", settings);
        Assert.DoesNotContain("HTTPS_PORTS", yaml);
    }

    [Theory]
    [InlineData("aca")]
    [InlineData("aks")]
    [InlineData("appservice")]
    public async Task Endpoint_without_an_address_is_left_out_at_once_and_does_not_fail_the_deploy(string kind)
    {
        var clock = Stopwatch.StartNew();
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, kind);
            var other = builder.AddPulumiAzureContainerAppEnvironment("other");
            var remote = builder.AddContainer("remote", "remote").WithHttpEndpoint(targetPort: 80).WithComputeEnvironment(other);
            builder.AddContainer("web", "web").WithComputeEnvironment(builder.CreateResourceBuilder(
                    builder.Resources.OfType<IComputeEnvironmentResource>().Single(e => e.Name == "env")))
                .WithEnvironment("REMOTE", remote.GetEndpoint("http"))
                .WithEnvironment("REMOTE_HEALTH", ReferenceExpression.Create($"{remote.GetEndpoint("http")}/health"))
                .WithEnvironment("KEPT", "kept");
            builder.Resources.OfType<PulumiStackResource>().Single().InfrastructureProvisioned = true;
        });

        Assert.DoesNotContain("REMOTE", yaml);
        Assert.Contains("KEPT", yaml);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(9), $"took {clock.Elapsed}");
    }

    [Theory]
    [InlineData("aca")]
    [InlineData("aks")]
    [InlineData("appservice")]
    public async Task Setting_that_cannot_be_resolved_after_provisioning_fails_the_generation(string kind)
    {
        Task<(string, Exception?)> Publish(bool provisioned) => PublishRunner.PublishAsync(builder =>
        {
            AddEnvironment(builder, kind);
            var stack = builder.Resources.OfType<PulumiStackResource>().Single();
            stack.InfrastructureProvisioned = provisioned;
            builder.AddContainer("web", "web").WithEnvironment(c => c.EnvironmentVariables["VAULT"] = new PulumiOutputReference(stack, "vaultUrl"));
        });

        Assert.Null((await Publish(false)).Item2);
        var error = (await Publish(true)).Item2;
        Assert.NotNull(error);
        Assert.Contains("environment variable 'VAULT' of 'web'", error.ToString());
    }

    [Fact]
    public void Only_an_output_that_depends_on_an_app_may_still_be_missing()
    {
        var builder = DistributedApplication.CreateBuilder();
        var stack = builder.AddPulumiStack("my-app", "dev").Resource;
        stack.InfrastructureProvisioned = true;

        void Generate(string output)
        {
            var program = new PulumiProgram();
            program.DeferEnvironmentVariable(NullLogger.Instance, stack, "X", "web", new PulumiOutputNotAvailableException(stack.Name, output));
            program.AddAppResource("webApp", new() { ["type"] = "t" });
            program.Resources["backend"] = new Dictionary<string, object?> { ["type"] = "t", ["properties"] = new Dictionary<string, object?> { ["url"] = "${webApp.fqdn}" } };
            program.Outputs["backendUrl"] = "${backend.url}";
            program.Outputs["vaultUri"] = "${vault.uri}";
            program.Complete();
        }

        Generate("backendUrl");
        Assert.Contains("'X' of 'web'", Assert.Throws<InvalidOperationException>(() => Generate("vaultUri")).Message);
        Assert.Throws<InvalidOperationException>(() => Generate("typo"));
    }

    [Theory]
    [InlineData("shared")]
    [InlineData("existing")]
    public async Task Supplied_resource_groups_are_the_ones_referenced(string group)
    {
        var yaml = Flat(await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            var site = builder.AddPulumiAzureAppServiceEnvironment("sites");
            var law = builder.AddPulumiLogAnalyticsWorkspace("law");
            builder.AddPulumiAzureContainerAppEnvironment("aca").WithAzureLogAnalyticsWorkspace(law);
            if (group == "shared")
            {
                var rg = builder.AddPulumiAzureResourceGroup("shared");
                site.WithResourceGroup(rg);
                law.WithResourceGroup(rg);
            }
            else
            {
                site.WithExistingResourceGroup("platform-rg");
                law.WithExistingResourceGroup("platform-rg");
            }
        }));

        Assert.DoesNotContain("sitesRg", yaml);
        Assert.DoesNotContain("lawRg", yaml);
        Assert.Contains(group == "shared"
            ? "scope: \"${shared.id}\""
            : "scope: \"/subscriptions/${clientConfig.subscriptionId}/resourceGroups/platform-rg\"", yaml);
        Assert.Contains($"getSharedKeys\" arguments: resourceGroupName: \"{(group == "shared" ? "${shared.name}" : "platform-rg")}\"", yaml);
    }

    [Theory]
    [InlineData(null, null, "scale: minReplicas: 1")]
    [InlineData(0, 3, "scale: minReplicas: 0 maxReplicas: 3")]
    public async Task Functions_app_keeps_a_configured_maximum_of_replicas(int? min, int? max, string scale)
    {
        var yaml = Flat(await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, "aca");
            var fn = builder.AddPulumiAzureFunctionsProject("func", ApiPath);
            if (max is not null) fn.WithPulumiContainerAppScale(min!.Value, max.Value);
        }));

        Assert.Contains("kind: \"functionapp\"", yaml);
        Assert.Contains(scale, yaml);
        if (max is null) Assert.DoesNotContain("maxReplicas", yaml);
    }

    [Fact]
    public void Tools_are_found_by_their_windows_extension()
    {
        var empty = Directory.CreateTempSubdirectory().FullName;
        var tools = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(tools, "az"), "");
        File.WriteAllText(Path.Combine(tools, "az.cmd"), "");

        Assert.Equal(Path.Combine(tools, "az.cmd"), CommandLineTool.FindOnPath("az", $"{empty};\"{tools}\"", ".exe;.cmd"));
        Assert.Null(CommandLineTool.FindOnPath("kubectl", tools, ".exe;.cmd"));
    }

    [Fact]
    public async Task Missing_tool_is_reported_as_not_installed()
    {
        var error = await Assert.ThrowsAsync<CommandLineToolNotFoundException>(() => CommandLineTool.RunAsync("no-such-tool-here", [], CancellationToken.None));
        Assert.Contains("Is it installed", error.Message);
    }
}
