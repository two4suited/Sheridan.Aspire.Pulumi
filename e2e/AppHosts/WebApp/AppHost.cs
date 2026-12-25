#pragma warning disable ASPIREPROBES001 // probes are experimental in Aspire
using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppConfiguration;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.ApplicationInsights;
using Sheridan.Aspire.Pulumi.Azure.AppService;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.OperationalInsights;
using Sheridan.Aspire.Pulumi.Azure.PostgreSQL;
using Sheridan.Aspire.Pulumi.Azure.Redis;
using Sheridan.Aspire.Pulumi.Azure.ServiceBus;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Azure.Storage;

// A frontend calling an API that uses storage, databases, messaging and configuration together.
var builder = DistributedApplication.CreateBuilder(args);

// Where the two apps are deployed: aca (Container Apps, unless set), appservice or aks. Each has its own
// stack, so that they can be deployed side by side.
var compute = builder.Configuration["E2E:Compute"] ?? "aca";
var stack = builder.AddPulumiStack(compute == "aca" ? "e2e-webapp" : $"e2e-webapp-{compute}", "dev");

// Some Azure names are shared by everyone. Set E2E__UniqueName to something of your own to deploy.
if (builder.Configuration["E2E:UniqueName"] is { Length: > 0 } uniqueName)
{
    stack.WithUniqueNames(uniqueName);
}

// East US unless set. Some subscriptions can't create every resource there.
if (builder.Configuration["E2E:Location"] is { Length: > 0 } location)
{
    stack.WithConfig("location", location);
}

// One group for the whole app, so that there is one thing to look at and to delete.
var group = builder.AddPulumiAzureResourceGroup("shared");

// E2E__SharedLogs=true (AKS only) puts Container Insights and Application Insights on one Log Analytics workspace.
var logs = builder.Configuration["E2E:SharedLogs"] == "true" && compute == "aks"
    ? builder.AddPulumiLogAnalyticsWorkspace("logs", group)
    : null;

// Appended to the two apps' names. Images are built under them, so set E2E__Suffix when another copy of this
// app is deployed from the same machine at the same time.
var suffix = builder.Configuration["E2E:Suffix"] ?? "";

IResourceBuilder<AzureKubernetesEnvironmentResource>? aks = null;
IResourceBuilder<IComputeEnvironmentResource> environment = compute switch
{
    "aca" => builder.AddPulumiAzureContainerAppEnvironment("env", group),
    "appservice" => builder.AddPulumiAzureAppServiceEnvironment("appsvc", group),
    "aks" => aks = Cluster(),
    _ => throw new InvalidOperationException($"E2E__Compute is '{compute}'. Use aca, appservice or aks."),
};

var storage = builder.AddPulumiStorage("storage", group).RunAsEmulator();
var blobs = storage.AddBlobs("blobs");
var queues = storage.AddQueues("queues");
var tables = storage.AddTables("tables");

var cosmos = builder.AddPulumiCosmosDB("cosmos", group).RunAsEmulator();
var items = cosmos.AddCosmosDatabase("db").AddContainer("items", "/id");

var postgres = builder.AddPulumiPostgreSQL("postgres", group).RunAsContainer();
// Some subscriptions can't create PostgreSQL where the rest of the app goes.
if (builder.Configuration["E2E:PostgresLocation"] is { Length: > 0 } postgresLocation)
{
    postgres.ConfigureInfrastructure(infra => infra.PostgreSqlFlexibleServer.Set("location", postgresLocation));
}

var appdb = postgres.AddDatabase("appdb");

var cache = builder.AddPulumiAzureManagedRedis("managed", group).RunAsContainer();

var messaging = builder.AddPulumiServiceBus("messaging", group).RunAsEmulator();
messaging.AddServiceBusQueue("orders");
messaging.AddServiceBusTopic("events")
    .AddServiceBusSubscription("audit")
    .WithProperties(subscription => subscription.Rules.Add(new("keep") { CorrelationFilter = { Subject = "keep" } }));

var appConfig = builder.AddPulumiAppConfiguration("appconfig", group).RunAsEmulator();

var backend = builder.AddDotnetProject($"backend{suffix}", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    // Also the local health check. A deployment only gets probes from this, so that no traffic reaches an app that isn't listening.
    .WithHttpProbe(ProbeType.Readiness, "/")
    .WithComputeEnvironment(environment)
    .WithReference(blobs)
    .WithReference(queues)
    .WithReference(tables)
    .WithReference(items)
    .WithReference(appdb)
    .WithReference(cache)
    .WithReference(messaging)
    .WithReference(appConfig)
    .WaitFor(storage)
    .WaitFor(items)
    .WaitFor(appdb)
    .WaitFor(cache)
    .WaitFor(messaging)
    .WaitFor(appConfig);
var checks = "blobs,queues,tables,items,appdb,managed,messaging,appconfig";

// No local counterpart, so these are only there when deployed.
if (builder.ExecutionContext.IsPublishMode)
{
    var vault = builder.AddPulumiAzureKeyVault("vault", group);
    var insights = builder.AddPulumiApplicationInsights("insights", group);
    if (logs is not null)
    {
        insights.WithLogAnalyticsWorkspace(logs);
    }

    var sqldb = builder.AddPulumiSql("sql", group).AddDatabase("sqldb");
    backend.WithReference(vault).WithReference(insights).WithReference(sqldb).WaitFor(sqldb);
    checks += ",vault,insights,sqldb";
}

// A second API, added by E2E__Extra to see that adding an app the backend reads, and removing it, recreates nothing.
if (builder.Configuration["E2E:Extra"] == "true")
{
    var extra = builder.AddDotnetProject("extra", "../../TestApi/TestApi.csproj")
        .WithHttpEndpoint()
        .WithHttpProbe(ProbeType.Readiness, "/")
        .WithComputeEnvironment(environment)
        .WithReference(tables)
        .WithEnvironment("E2E__Checks", "tables")
        .WaitFor(storage);
    backend.WithReference(extra).WaitFor(extra);
}

// A worker and a job reading Service Bus queues, added by E2E__Work. Container Apps only.
if (builder.Configuration["E2E:Work"] == "true" && compute == "aca")
{
    messaging.AddServiceBusQueue("work");
    messaging.AddServiceBusQueue("jobs");
    checks += ",work";

    var worker = builder.AddDotnetProject("worker", "../../TestApi/TestApi.csproj")
        .WithComputeEnvironment(environment)
        .WithReference(messaging)
        .WithReference(blobs)
        .WithEnvironment("E2E__Role", "worker")
        .WaitFor(storage)
        .WaitFor(messaging);
    // The namespace's Azure name, which the KEDA rule needs. Read it from the resource group after the first deploy.
    if (builder.Configuration["E2E:ServiceBusNamespace"] is { Length: > 0 } serviceBusNamespace)
    {
        worker.PublishAsPulumiContainerApp(scale =>
        {
            scale.MinReplicas = 0;
            scale.MaxReplicas = 3;
            scale.PollingInterval = 5;
            scale.AddCustomRule("queue", "azure-servicebus",
                new Dictionary<string, string> { ["namespace"] = serviceBusNamespace, ["queueName"] = "work", ["messageCount"] = "1" },
                useEnvironmentIdentity: true);
        });
    }

    var job = builder.AddDotnetProject("job", "../../TestApi/TestApi.csproj")
        .WithComputeEnvironment(environment)
        .WithReference(messaging)
        .WithReference(blobs)
        .WithEnvironment("E2E__Role", "job")
        .WaitFor(storage)
        .WaitFor(messaging);
    // Started by hand, or by the messages on its queue once the namespace's name is given.
    if (builder.Configuration["E2E:ServiceBusNamespace"] is { Length: > 0 } jobNamespace)
    {
        job.PublishAsEventTriggeredPulumiContainerAppJob(scale => scale.AddRule("jobs", "azure-servicebus",
            new Dictionary<string, string> { ["namespace"] = jobNamespace, ["queueName"] = "jobs", ["messageCount"] = "1" },
            useEnvironmentIdentity: true));
    }
    else
    {
        job.PublishAsPulumiContainerAppJob();
    }
}

backend.WithEnvironment("E2E__Checks", checks);

var web = builder.AddDotnetProject($"web{suffix}", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpProbe(ProbeType.Readiness, "/")
    .WithComputeEnvironment(environment)
    .WithReference(backend)
    .WaitFor(backend);
if (suffix.Length > 0)
{
    web.WithEnvironment("E2E__Upstreams", backend.Resource.Name);
}

// The other two give an external endpoint a public address themselves. AKS needs a gateway in front.
if (aks is not null)
{
    var vnet = builder.AddPulumiVirtualNetwork("vnet", group, "10.1.0.0/16");
    aks.WithSubnet(vnet.AddSubnet("aks-subnet", "10.1.0.0/20"));
    var alb = aks.AddLoadBalancer("alb", vnet.AddSubnet("alb-subnet", "10.1.16.0/24"));
    var gateway = aks.AddGateway("public")
        .WithLoadBalancer(alb)
        .WithRoute("/", web.GetEndpoint("http"));
    // cert-manager in the cluster, to issue that certificate. Its issuer and Certificate are applied with kubectl.
    if (builder.Configuration["E2E:CertManager"] == "true")
    {
        aks.AddCertManager("certs");
    }

    // HTTPS with the certificate in the public-tls secret, which you create in the cluster.
    if (builder.Configuration["E2E:Tls"] == "true")
    {
        gateway.WithHostname("web.e2e.test").WithTls();
    }
}

// AKS, with the node size of E2E__VmSize when the subscription has no quota for the default.
IResourceBuilder<AzureKubernetesEnvironmentResource> Cluster()
{
    var cluster = builder.AddPulumiKubernetes("aks", group);
    if (builder.Configuration["E2E:VmSize"] is { Length: > 0 } vmSize)
    {
        cluster.WithSystemNodePool(vmSize);
        cluster.AddNodePool("apps", vmSize);
    }

    if (logs is not null)
    {
        cluster.WithContainerInsights(logs);
    }

    return cluster;
}

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class WebAppAppHost;
