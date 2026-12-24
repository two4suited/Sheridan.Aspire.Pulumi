using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.Storage;

var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-network", "dev");

// Storage account and vault names are shared by all of Azure. Set E2E__UniqueName to something of your own to deploy.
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

var vnet = builder.AddPulumiVirtualNetwork("vnet", group, "10.0.0.0/16");

// The apps leave through the NAT gateway. The rules let clients reach the ingress (80 and 443, and the ports they are
// forwarded to) and stop plain HTTP going out, which /egress checks.
var apps = vnet.AddSubnet("apps", "10.0.0.0/23")
    .WithNatGateway(builder.AddPulumiNatGateway("nat", group))
    .AllowInbound(port: "80", from: "Internet")
    .AllowInbound(port: "443", from: "Internet")
    .AllowInbound(port: "31080", from: "Internet")
    .AllowInbound(port: "31443", from: "Internet")
    .DenyOutbound(port: "80", to: AzureServiceTags.Internet);

// A group of its own, with one rule given in full and one added by the shorthand. Only that it deploys is tested: Azure
// doesn't apply security rules to private endpoints unless the subnet's network policies for them are on.
var endpointRules = builder.AddPulumiNetworkSecurityGroup("endpoint-rules", group)
    .WithSecurityRule(new AzureSecurityRule
    {
        Name = "deny-internet",
        Priority = 1000,
        Direction = SecurityRuleDirection.Inbound,
        Access = SecurityRuleAccess.Deny,
        SourceAddressPrefix = AzureServiceTags.Internet,
    });
var endpoints = vnet.AddSubnet("endpoints", "10.0.2.0/24")
    .WithNetworkSecurityGroup(endpointRules)
    .AllowInbound(port: "443", from: AzureServiceTags.VirtualNetwork);

var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group).WithDelegatedSubnet(apps);

// Blobs through the built-in private endpoint, queues through a private link target that wraps the same account.
var storage = builder.AddPulumiStorage("storage", group).RunAsEmulator();
var blobs = storage.AddBlobs("blobs");
var queues = storage.AddQueues("queues");
endpoints.AddPrivateEndpoint(blobs);
endpoints.AddPrivateEndpoint(builder.AddPulumiPrivateLinkTarget(
    "queue-link", ((IPulumiAzureResourceWithId)storage.Resource).IdExpression, "queue", "privatelink.queue.core.windows.net"));

// In the perimeter in Learning mode, which only logs: the account stays public.
var audit = builder.AddPulumiStorage("audit", group).RunAsEmulator();
var learnBlobs = audit.AddBlobs("learnblobs");

// Not "api": the name is also the local image's, which other test apps being deployed from this machine would overwrite.
var api = builder.AddDotnetProject("netapi", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(blobs)
    .WithReference(queues)
    .WithReference(learnBlobs)
    .WaitFor(storage)
    .WaitFor(audit);
var checks = "blobs,queues,learnblobs";

// The network is inert locally, so these are only there when deployed.
if (builder.ExecutionContext.IsPublishMode)
{
    // The subscription deployed to. A perimeter rule lets its managed identities in; without it the vault refuses the app.
    var subscription = builder.Configuration["E2E:SubscriptionId"] is { Length: > 0 } id
        ? id
        : throw new InvalidOperationException("Set E2E__SubscriptionId to the subscription you deploy to.");

    var perimeter = builder.AddPulumiNetworkSecurityPerimeter("nsp", group)
        .WithAccessRule(new AzureNspAccessRule
        {
            Name = "allow-my-subscription",
            Direction = NetworkSecurityPerimeterAccessRuleDirection.Inbound,
            Subscriptions = { subscription },
        })
        .WithAccessRule(new AzureNspAccessRule
        {
            // A documentation range, so that it lets nobody in.
            Name = "allow-example-range",
            Direction = NetworkSecurityPerimeterAccessRuleDirection.Inbound,
            AddressPrefixes = { "203.0.113.0/24" },
        });
    var vault = builder.AddPulumiAzureKeyVault("vault", group).WithNetworkSecurityPerimeter(perimeter);
    audit.WithNetworkSecurityPerimeter(perimeter, NetworkSecurityPerimeterAssociationAccessMode.Learning);

    api.WithReference(vault);
    checks += ",vault,network";
}

api.WithEnvironment("E2E__Checks", checks);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class NetworkAppHost;
