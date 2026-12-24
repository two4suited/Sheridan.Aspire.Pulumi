#pragma warning disable ASPIREPROBES001 // probes are experimental in Aspire
using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.ApiManagement;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Network;

// API Management in front of an app on Container Apps.
var builder = DistributedApplication.CreateBuilder(args);

// A service made by another stack: only APIs are added to it, on a stack of their own.
var existing = builder.Configuration["E2E:Apim:Existing"];
var stack = builder.AddPulumiStack(existing is null ? "e2e-apim" : "e2e-apim-existing", "dev");

// API Management names are shared by all of Azure. Set E2E__UniqueName to something of your own to deploy.
if (builder.Configuration["E2E:UniqueName"] is { Length: > 0 } uniqueName)
{
    stack.WithUniqueNames(uniqueName);
}

// East US unless set. Some subscriptions can't create every resource there.
if (builder.Configuration["E2E:Location"] is { Length: > 0 } location)
{
    stack.WithConfig("location", location);
}

var group = builder.AddPulumiAzureResourceGroup("shared");

if (existing is not null)
{
    var shared = builder.AddPulumiAzureApiManagement("apim", group)
        .AsExisting(existing, builder.Configuration["E2E:Apim:ExistingGroup"]);
    var backend = shared.AddBackend("existing-backend", builder.Configuration["E2E:Apim:BackendUrl"]!);
    var api = shared.AddApi("existing-api", "existing", subscriptionRequired: false).WithBackend(backend);
    api.AddOperation("existing-echo", "GET", "/echo/{id}");
    builder.Build().Run();
    return;
}

var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group);

var app = builder.AddDotnetProject("apimback", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpProbe(ProbeType.Readiness, "/")
    .WithComputeEnvironment(environment);

// Consumption unless set: it is the quickest and cheapest. Developer is the cheapest that goes in a virtual network.
var sku = Enum.Parse<AzureApiManagementSku>(builder.Configuration["E2E:Apim:Sku"] ?? nameof(AzureApiManagementSku.Consumption), ignoreCase: true);
var apim = builder.AddPulumiAzureApiManagement("apim", group, new AzureApiManagementOptions
{
    PublisherEmail = "e2e@example.com",
    PublisherName = "E2E",
    Sku = sku,
});

if (bool.TryParse(builder.Configuration["E2E:Apim:VNet"], out var on) && on)
{
    var vnet = builder.AddPulumiVirtualNetwork("vnet", group, "10.2.0.0/16");
    var subnet = vnet.AddSubnet("apim-subnet", "10.2.0.0/27")
        .AllowInbound(port: "443", from: "Internet", to: "VirtualNetwork")
        .AllowInbound(port: "3443", from: "ApiManagement", to: "VirtualNetwork")
        .AllowInbound(port: "6390", from: "AzureLoadBalancer", to: "VirtualNetwork");
    apim.WithDelegatedSubnet(subnet);
}

apim.AddNamedValue("e2e-plain", "plain-value");
apim.AddSecretNamedValue("e2e-secret", builder.AddParameter("apimsecret", secret: true));
apim.WithInboundPolicy("""<set-header name="x-e2e-service" exists-action="override"><value>{{e2e-plain}}</value></set-header>""");

var appBackend = apim.AddBackend("app-backend", app);

// Operations from an OpenAPI file, and a policy with both named values.
var imported = apim.AddApi("imported-api", "imported", subscriptionRequired: false)
    .WithOpenApi("openapi.yaml")
    .WithBackend(appBackend)
    .WithInboundPolicy("""<set-header name="x-e2e-api" exists-action="override"><value>{{e2e-plain}}/{{e2e-secret}}</value></set-header>""");

// Modeled operations with path parameters, an operation policy, and a subscription through a product.
var modeled = apim.AddApi("modeled-api", "modeled").WithBackend(appBackend);
modeled.AddOperation("echo-one", "GET", "/echo/{id}")
    .WithInboundPolicy("""<set-header name="x-e2e-operation" exists-action="override"><value>echo-one</value></set-header>""");
apim.AddProduct("e2e-product", "E2E product").WithApi(modeled);

// No operations of its own, so every method and path is forwarded.
apim.AddApi("proxy-api", "proxy", app, subscriptionRequired: false);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class ApiManagementAppHost;
