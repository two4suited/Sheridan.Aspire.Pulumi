using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.FrontDoor;
using Sheridan.Aspire.Pulumi.Azure.WebPubSub;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Hubs are provisioned after the apps their event handlers point at (issue #264).</summary>
public sealed class WebPubSubHubTests
{
    private const string HubId = "pubsubchat";

    private sealed class App
    {
        public IDistributedApplicationBuilder Builder { get; } =
            DistributedApplication.CreateBuilder(["--publisher", "manifest", "--output-path", Path.GetTempPath()]);
        public IResourceBuilder<PulumiStackResource> Stack { get; }
        public IResourceBuilder<AzureWebPubSubResource> PubSub { get; }
        public IResourceBuilder<AzureWebPubSubHubResource> Hub { get; }

        public App()
        {
            Stack = Builder.AddPulumiStack("infra", "dev");
            PubSub = Builder.AddPulumiWebPubSub("pubsub", Builder.Rg("pubsub").WithPulumiStack(Stack)).WithPulumiStack(Stack);
            Hub = PubSub.AddHub("chat");
        }

        public IResourceBuilder<ContainerResource> AddApi(IResourceBuilder<IComputeEnvironmentResource> env, bool external = true)
        {
            var api = Builder.AddContainer("api", "x").WithHttpEndpoint(targetPort: 8080);
            if (external) api.WithExternalHttpEndpoints();
            // What the environment's prepare step does for every compute resource it deploys.
            api.Resource.Annotations.Add(new DeploymentTargetAnnotation(new PulumiContainerAppResource("api", api.Resource))
            {
                ComputeEnvironment = env.Resource,
            });
            return api;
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

    private static Dictionary<string, object?> HubProperties(PulumiProgram program) =>
        Map(Map(Map(program.Resources[HubId])["properties"])["properties"]);

    private static string Url(PulumiProgram program) =>
        (string)Map(Assert.Single((List<object?>)HubProperties(program)["eventHandlers"]!))["urlTemplate"]!;

    [Fact]
    public async Task Handler_url_referencing_a_container_app_endpoint_creates_the_hub_after_the_app()
    {
        var app = new App();
        var env = app.Builder.AddPulumiAzureContainerAppEnvironment("aca", app.Builder.Rg("aca"));
        var api = app.AddApi(env);
        api.WithReference(app.Hub);
        app.Hub.AddEventHandler(ReferenceExpression.Create($"{api.GetEndpoint("http")}/hubs/{{event}}?q=1"), "*", ["connected"]);

        var program = await app.GenerateAsync();

        Assert.Equal("https://${apiApp.configuration.ingress.fqdn}/hubs/{event}?q=1", Url(program));
        // The hub waits for the app, so the provision pass leaves it out; the service does not wait for anything.
        Assert.Contains(HubId, program.GetDeferredResources());
        Assert.DoesNotContain(program.GetInfrastructureTargets(), t => t.Name is HubId or "apiApp");
        Assert.Contains(program.GetInfrastructureTargets(), t => t.Name == "pubsub");
        var provision = program.ToProvisionYaml("p", "d")!;
        Assert.DoesNotContain("azure-native:webpubsub:WebPubSubHub", provision);
        Assert.Contains("azure-native:webpubsub:WebPubSub", provision);
    }

    [Fact]
    public async Task Handler_url_can_use_endpoint_properties_and_app_service_sites()
    {
        var app = new App();
        var env = app.Builder.AddPulumiAzureAppServiceEnvironment("appsvc", app.Builder.Rg("appsvc"));
        var api = app.AddApi(env);
        var http = api.GetEndpoint("http");
        app.Hub.AddEventHandler(ReferenceExpression.Create(
            $"{http.Property(EndpointProperty.Scheme)}://{http.Property(EndpointProperty.HostAndPort)}/api"));

        var program = await app.GenerateAsync();

        Assert.Equal("https://${apiSite.defaultHostName}:443/api", Url(program));
        Assert.Contains(HubId, program.GetDeferredResources());
    }

    [Fact]
    public async Task Handler_url_can_use_a_front_door_endpoint_contributed_after_the_hub()
    {
        var app = new App();
        var env = app.Builder.AddPulumiAzureContainerAppEnvironment("aca", app.Builder.Rg("aca"));
        var api = app.AddApi(env);
        var frontDoor = app.Builder.AddPulumiFrontDoor("fd", app.Builder.Rg("fd")).WithPulumiStack(app.Stack).WithOrigin(api);
        app.Hub.AddEventHandler(ReferenceExpression.Create($"{frontDoor.Resource.GetEndpointUrl("api")}/api/{{event}}"));

        var program = await app.GenerateAsync();

        Assert.Equal("https://${fdapiEndpoint.hostName}/api/{event}", Url(program));
    }

    [Fact]
    public async Task Literal_handler_urls_stay_in_the_provision_pass()
    {
        var app = new App();
        app.Hub.AddEventHandler("https://example.com/api/{hub}/{event}");

        var program = await app.GenerateAsync();

        Assert.Equal("https://example.com/api/{hub}/{event}", Url(program));
        Assert.Contains(program.GetInfrastructureTargets(), t => t.Name == HubId);
    }

    [Fact]
    public async Task Internal_ingress_is_rejected()
    {
        var app = new App();
        var env = app.Builder.AddPulumiAzureContainerAppEnvironment("aca", app.Builder.Rg("aca"));
        var api = app.AddApi(env, external: false);
        app.Hub.AddEventHandler(ReferenceExpression.Create($"{api.GetEndpoint("http")}/api"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(app.GenerateAsync);
        Assert.Contains("WithExternalHttpEndpoints", ex.Message);
    }

    [Fact]
    public async Task Endpoint_without_a_public_compute_environment_fails_instead_of_hanging()
    {
        var app = new App();
        var api = app.Builder.AddContainer("api", "x").WithHttpEndpoint();
        app.Hub.AddEventHandler(ReferenceExpression.Create($"{api.GetEndpoint("http")}/api"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(app.GenerateAsync);
        Assert.Contains("hub 'chat'", ex.Message);
    }

    [Fact]
    public async Task Redeploy_updates_the_hub_in_place_unless_its_app_is_new()
    {
        var app = new App();
        var env = app.Builder.AddPulumiAzureContainerAppEnvironment("aca", app.Builder.Rg("aca"));
        var api = app.AddApi(env);
        app.Hub.AddEventHandler(ReferenceExpression.Create($"{api.GetEndpoint("http")}/api"));
        var program = await app.GenerateAsync();
        const string Hub = "azure-native:webpubsub:WebPubSubHub::pubsubchat";

        var inState = program.PlanProvision("p", "d", new HashSet<string> { Hub, "azure-native:app:ContainerApp::apiApp" });
        Assert.Null(inState.ProvisionYaml);
        Assert.Contains(inState.ExtraTargets, t => t.Name == HubId);

        var newApp = program.PlanProvision("p", "d", new HashSet<string> { Hub });
        Assert.Contains("ignoreChanges", newApp.ProvisionYaml);
        Assert.Contains(newApp.ExtraTargets, t => t.Name == HubId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Environments_with_public_access_disabled_are_rejected(bool appService)
    {
        var app = new App();
        IResourceBuilder<IComputeEnvironmentResource> env = appService
            ? app.Builder.AddPulumiAzureAppServiceEnvironment("appsvc", app.Builder.Rg("appsvc"))
            : app.Builder.AddPulumiAzureContainerAppEnvironment("aca", app.Builder.Rg("aca"));
        var api = app.AddApi(env);
        env.Resource.Annotations.Add(new PulumiPrivateLinkTargetAnnotation(app.PubSub.Resource));
        app.Hub.AddEventHandler(ReferenceExpression.Create($"{api.GetEndpoint("http")}/api"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(app.GenerateAsync);
        Assert.Contains("public network access disabled", ex.Message);
    }

    [Fact]
    public async Task Container_app_jobs_are_rejected()
    {
        var app = new App();
        var env = app.Builder.AddPulumiAzureContainerAppEnvironment("aca", app.Builder.Rg("aca"));
        var api = app.AddApi(env);
        api.Resource.Annotations.Add(new PulumiContainerAppJobAnnotation(null));
        app.Hub.AddEventHandler(ReferenceExpression.Create($"{api.GetEndpoint("http")}/api"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(app.GenerateAsync);
        Assert.Contains("job", ex.Message);
    }

    [Fact]
    public async Task Apps_in_another_stack_are_rejected()
    {
        var app = new App();
        var other = app.Builder.AddPulumiStack("apps", "dev");
        var env = app.Builder.AddPulumiAzureContainerAppEnvironment("aca", app.Builder.Rg("aca").WithPulumiStack(other)).WithPulumiStack(other);
        var api = app.AddApi(env);
        app.Hub.AddEventHandler(ReferenceExpression.Create($"{api.GetEndpoint("http")}/api"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(app.GenerateAsync);
        Assert.Contains("share a stack", ex.Message);
    }

    [Fact]
    public async Task Hub_overlay_customizes_the_hub_resource()
    {
        var app = new App();
        app.Hub.ConfigureInfrastructure(infra => infra.Hub.Set("properties.anonymousConnectPolicy", "allow"));

        var program = await app.GenerateAsync();

        Assert.Equal("allow", HubProperties(program)["anonymousConnectPolicy"]);
    }

    [Fact]
    public async Task AddHub_uses_the_hub_name_for_the_azure_hub()
    {
        var app = new App();
        app.PubSub.AddHub("chat-admin", "Admin");

        var program = await app.GenerateAsync();

        Assert.Equal("Admin", Map(Map(program.Resources["pubsubchatAdmin"])["properties"])["hubName"]);
    }
}
