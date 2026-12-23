using System.Text.RegularExpressions;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.FrontDoor;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Images, entrypoints, arguments and service discovery of the containers the compute environments deploy.</summary>
public sealed class ComputeContainerTests
{
    private static readonly string ApiPath = TestProjects.Create("Compute.Api.csproj");
    private static readonly string WebPath = TestProjects.Create("Compute.Web.csproj");

    private static void AddEnvironment(IDistributedApplicationBuilder builder, string kind)
    {
        builder.AddPulumiStack("my-app", "dev");
        if (kind == "aca") builder.AddPulumiAzureContainerAppEnvironment("env");
        else if (kind == "appservice") builder.AddPulumiAzureAppServiceEnvironment("env").WithDashboard(false);
        else builder.AddPulumiKubernetes("env");
    }

    [Theory]
    [InlineData("aca", "image: \"redis:7\"", "image: \"${envRegistry.loginServer}/api:")]
    [InlineData("aks", "image: \"redis:7\"", "image: \"${envRegistry.loginServer}/api:")]
    [InlineData("appservice", "linuxFxVersion: \"DOCKER|redis:7\"", "linuxFxVersion: \"DOCKER|${envRegistry.loginServer}/api:")]
    public async Task Prebuilt_image_is_used_as_is_and_built_images_come_from_the_registry(string kind, string prebuilt, string built)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, kind);
            builder.AddContainer("cache", "redis", "7").WithHttpEndpoint(targetPort: 8080);
            builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint();
        });

        Assert.Contains(prebuilt, yaml);
        Assert.Contains(built, yaml);
        Assert.DoesNotContain("loginServer}/cache", yaml);
    }

    [Fact]
    public async Task App_service_pulls_with_the_identity_only_from_azure_registries()
    {
        static Task<string> Publish(string image) => PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, "appservice");
            builder.AddContainer("cache", image);
        });

        Assert.DoesNotContain("acrUseManagedIdentityCreds", await Publish("redis"));
        Assert.Contains("acrUseManagedIdentityCreds", await Publish("shared.azurecr.io/redis"));
    }

    [Theory]
    [InlineData("aca")]
    [InlineData("aks")]
    public async Task Entrypoint_and_arguments_are_passed_to_the_container(string kind)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, kind);
            var password = builder.AddParameter("password", "s3cret-value", secret: true);
            builder.AddContainer("cache", "redis", "7").WithEntrypoint("redis-server")
                .WithArgs("--appendonly", "yes", "--dir", "${HOME}/data", "--requirepass", password);
        });

        Assert.Matches(new Regex(@"command:\s+- ""?redis-server"), yaml);
        Assert.Matches(new Regex(@"args:\s+- ""?--appendonly""?\s+- ""?yes""?\s+- ""?--dir""?\s+- ""\$\$\{HOME\}/data""\s+- ""?--requirepass""?\s+- ""\$\{aspireSecret"), yaml);
        Assert.DoesNotContain("s3cret-value", yaml);
    }

    [Theory]
    [InlineData("aca")]
    [InlineData("aks")]
    public async Task Arguments_that_read_an_output_that_does_not_exist_yet_are_left_out_together(string kind)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, kind);
            var vault = builder.AddPulumiAzureKeyVault("vault");
            builder.AddContainer("worker", "worker").WithArgs("--vault", vault.Resource.VaultUri);
        });

        Assert.DoesNotContain("args:", yaml);
        Assert.DoesNotContain("--vault", yaml);
    }

    [Theory]
    [InlineData("aca")]
    [InlineData("aks")]
    public async Task Secrets_an_argument_callback_reads_itself_stay_out_of_the_program(string kind)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, kind);
            var api = builder.AddContainer("api", "api").WithHttpEndpoint(targetPort: 80);
            builder.AddContainer("worker", "worker").WithArgs(c =>
            {
                PulumiSecretScope.Record("output-s3cret");
                c.Args.Add("--key=output-s3cret");
                c.Args.Add(ReferenceExpression.Create($"${{KEY:-{"output-s3cret"}}} {api.GetEndpoint("http")}"));
            });
        });

        Assert.DoesNotContain("output-s3cret", yaml);
        Assert.Matches(new Regex(@"args:\s+- ""\$\{aspireSecret"), yaml);
    }

    [Theory]
    [InlineData("aca", "https://api.internal.${env.defaultDomain}")]
    [InlineData("aks", "http://api-service:80")]
    public async Task Literal_text_next_to_an_endpoint_in_an_argument_is_escaped(string kind, string address)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, kind);
            var api = builder.AddContainer("api", "api").WithHttpEndpoint(targetPort: 80);
            builder.AddContainer("worker", "worker").WithArgs(ReferenceExpression.Create($"--x=${{HOME}}/{api.GetEndpoint("http")}"));
        });

        Assert.Contains($"\"--x=$${{HOME}}/{address}\"", yaml);
    }

    [Theory]
    [InlineData("aca", "cache")]
    [InlineData("aks", "cache-service")]
    public async Task Uri_formatted_connection_strings_resolve_and_keep_the_password_secret(string kind, string host)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, kind);
            var password = builder.AddParameter("password", "s3cret/value", secret: true);
            var cache = builder.AddContainer("cache", "redis").WithEndpoint(port: 6379, targetPort: 6379, scheme: "tcp", name: "tcp");
            var tcp = cache.GetEndpoint("tcp");
            builder.AddContainer("web", "web")
                .WithEnvironment("ADDRESS", ReferenceExpression.Create($"redis://{tcp.Property(EndpointProperty.Host):uri}:{tcp.Property(EndpointProperty.Port)}"))
                .WithEnvironment("CACHE_URI", ReferenceExpression.Create($"redis://:{password.Resource:uri}@{tcp.Property(EndpointProperty.HostAndPort)}"));
        });

        Assert.Contains($"redis://{host}:6379", yaml);
        Assert.Contains("aspireSecret", yaml);
        Assert.DoesNotContain("s3cret", yaml);
    }

    [Theory]
    [InlineData("aca")]
    [InlineData("appservice")]
    public async Task Environment_values_that_look_like_expressions_stay_literal(string kind)
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, kind);
            var layout = builder.AddParameter("layout", "${longdate} ${message}");
            builder.AddContainer("web", "nginx").WithHttpEndpoint(targetPort: 8080)
                .WithEnvironment("REGION", "deployed to ${location}")
                .WithEnvironment("BY_HAND", "pre$${location}")
                .WithEnvironment("DOLLARS", "pa$$word")
                .WithEnvironment("LAYOUT", layout);
        });

        Assert.Contains("deployed to $${location}", yaml);
        Assert.Contains("pre$$$${location}", yaml);
        Assert.Contains("pa$$$word", yaml);
        Assert.Contains("$${longdate} $${message}", yaml);
    }

    [Fact]
    public async Task The_domain_stays_an_expression_beside_literal_text()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, "aca");
            var api = builder.AddContainer("api", "nginx").WithHttpEndpoint(targetPort: 8080);
            var key = builder.AddParameter("key", "s3cret-value", secret: true);
            builder.AddContainer("web", "nginx")
                .WithEnvironment("URL", ReferenceExpression.Create($"{api.GetEndpoint("http")}/${{path}}"))
                .WithEnvironment("SIGNED", ReferenceExpression.Create($"{api.GetEndpoint("http")}?k={key}&x=${{y}}"));
        });

        Assert.Contains("${env.defaultDomain}/$${path}", yaml);
        Assert.Contains("x=$${y}", yaml);
        Assert.DoesNotContain("$${env.defaultDomain}", yaml);
        Assert.DoesNotContain("$${aspireSecret", yaml);
    }

    [Fact]
    public async Task A_front_door_in_another_stack_than_its_app_is_not_published()
    {
        var (_, error) = await PublishRunner.PublishAsync(builder =>
        {
            var apps = builder.AddPulumiStack("apps", "dev");
            var edge = builder.AddPulumiStack("edge", "dev");
            var env = builder.AddPulumiAzureContainerAppEnvironment("env").WithPulumiStack(apps);
            var web = builder.AddContainer("web", "nginx").WithHttpEndpoint(targetPort: 8080).WithExternalHttpEndpoints()
                .WithComputeEnvironment(env);
            builder.AddPulumiFrontDoor("fd").WithPulumiStack(edge).WithOrigin(web);
        });

        Assert.Contains("of 'web', which is in stack 'apps'", error?.ToString());
    }

    [Fact]
    public async Task Stacks_that_read_nothing_of_each_other_are_published()
    {
        await PublishRunner.YamlAsync(builder =>
        {
            var one = builder.AddPulumiStack("one", "dev");
            var two = builder.AddPulumiStack("two", "dev");
            // A private DNS zone reads ${pulumi.stack}, which this short name is a prefix of.
            builder.AddPulumiAzureKeyVault("p").WithPulumiStack(two);
            var vnet = builder.AddPulumiVirtualNetwork("vnet").WithPulumiStack(one);
            vnet.AddSubnet("endpoints", "10.0.0.0/24").AddPrivateEndpoint(
                builder.AddPulumiAzureContainerAppEnvironment("env").WithPulumiStack(one));
        });
    }

    [Fact]
    public async Task A_program_that_reads_another_stack_is_not_published()
    {
        var (_, error) = await PublishRunner.PublishAsync(builder =>
        {
            var data = builder.AddPulumiStack("data", "dev");
            var apps = builder.AddPulumiStack("apps", "dev");
            var storage = builder.AddPulumiAzureStorage("storage").WithPulumiStack(data);
            var env = builder.AddPulumiAzureContainerAppEnvironment("env").WithPulumiStack(apps);
            builder.AddContainer("web", "nginx").WithComputeEnvironment(env).WithReference(storage.AddBlobs("blobs"));
        });

        Assert.Contains("reads 'envIdentity' of 'env', which is in stack 'apps'", error?.ToString());
    }

    [Fact]
    public async Task Unresolved_argument_after_provisioning_is_an_error()
    {
        var builder = DistributedApplication.CreateBuilder();
        var stack = builder.AddPulumiStack("my-app", "dev").Resource;
        stack.InfrastructureProvisioned = true;
        var worker = builder.AddContainer("worker", "worker").WithArgs("--vault", new PulumiOutputReference(stack, "vaultUri"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ComputeContainer.ArgumentsAsync(
            worker.Resource, builder.ExecutionContext, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, stack,
            async (value, ct) => value is IValueProvider p ? await p.GetValueAsync(ct) : (string)value, CancellationToken.None));

        Assert.Contains("command-line argument of 'worker'", error.Message);
    }

    [Fact]
    public async Task Aks_references_to_other_workloads_resolve_to_their_service()
    {
        var yaml = await PublishRunner.YamlAsync(builder =>
        {
            AddEnvironment(builder, "aks");
            var api = builder.AddDotnetProject("apiservice", ApiPath).WithHttpEndpoint().WithHttpsEndpoint();
            var cache = builder.AddContainer("cache", "redis").WithEndpoint(port: 6380, targetPort: 6379, scheme: "tcp", name: "tcp");
            var http = api.GetEndpoint("http");
            var tls = builder.AddContainer("tls", "tls").WithHttpsEndpoint(targetPort: 8443);
            builder.AddDotnetProject("web", WebPath).WithHttpEndpoint().WithHttpsEndpoint()
                .WithReference(api)
                .WithReference(api, "backend")
                .WithEnvironment("API_HEALTH", ReferenceExpression.Create($"{http}/health"))
                .WithEnvironment("API_HOST", http.Property(EndpointProperty.Host))
                .WithEnvironment("CACHE", cache.GetEndpoint("tcp").Property(EndpointProperty.HostAndPort))
                .WithEnvironment("TLS_HTTPS", tls.GetEndpoint("https"))
                .WithArgs("--api", http);
        });

        Assert.Contains("services__apiservice__http__0: \"http://apiservice-service:8080\"", yaml);
        Assert.Contains("API_HEALTH: \"http://apiservice-service:8080/health\"", yaml);
        Assert.Contains("API_HOST: \"apiservice-service\"", yaml);
        Assert.Contains("CACHE: \"cache-service:6379\"", yaml);
        Assert.Matches(new Regex(@"- ""?--api""?\s+- ""http://apiservice-service:8080"""), yaml);
        // The workload serves plain HTTP, so clients must not be sent to, nor the app told to bind, HTTPS.
        Assert.DoesNotContain("services__apiservice__https__0", yaml);
        Assert.DoesNotContain("https://apiservice-service", yaml);
        Assert.Contains("TLS_HTTPS: \"https://tls-service:8443\"", yaml);
        Assert.Contains("APISERVICE_HTTP: ", yaml);
        Assert.DoesNotContain("HTTPS_PORTS", yaml);
    }

    [Fact]
    public async Task Existing_aks_cluster_credentials_are_read_from_the_group_of_the_cluster()
    {
        static Task<string> Publish(string? group) => PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev");
            builder.AddPulumiKubernetes("aks").AsExisting("shared-aks", group);
            builder.AddDotnetProject("api", ApiPath).WithHttpEndpoint();
        });
        static string CredentialsGroup(string yaml) =>
            Regex.Match(yaml, @"listManagedClusterUserCredentials""?\s+arguments:\s+resourceGroupName: ""?([^""\s]+)").Groups[1].Value;

        Assert.Equal("platform-rg", CredentialsGroup(await Publish("platform-rg")));
        Assert.Equal("${aksRg.name}", CredentialsGroup(await Publish(null)));
    }
}
