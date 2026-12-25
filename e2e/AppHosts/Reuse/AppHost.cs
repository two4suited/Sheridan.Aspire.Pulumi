using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.ApplicationInsights;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.CognitiveServices;
using Sheridan.Aspire.Pulumi.Azure.ContainerRegistry;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.FrontDoor;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Kusto;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.OperationalInsights;
using Sheridan.Aspire.Pulumi.Azure.PostgreSQL;
using Sheridan.Aspire.Pulumi.Azure.Sandboxes;
using Sheridan.Aspire.Pulumi.Azure.Search;
using Sheridan.Aspire.Pulumi.Azure.Storage;

// The AsExisting paths that Shared/Existing, DataExisting and Messaging don't cover (#491). Deploy only.
// E2E__Set picks the resources: data, network, ai, kusto or sandbox. Without E2E__Existing__Group the stack makes them;
// with it, the stack takes them with AsExisting from that group, by the names in E2E__Existing__*, and adds an app.
var builder = DistributedApplication.CreateBuilder(args);

var set = builder.Configuration["E2E:Set"] ?? "data";
if (set is not ("data" or "network" or "ai" or "kusto" or "sandbox"))
{
    throw new InvalidOperationException($"E2E__Set is '{set}'. Use data, network, ai, kusto or sandbox.");
}

var sharedGroup = builder.Configuration["E2E:Existing:Group"];
var existing = sharedGroup is { Length: > 0 };

var stack = builder.AddPulumiStack($"e2e-reuse-{set}-{(existing ? "existing" : "shared")}", "dev");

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

var group = builder.AddPulumiAzureResourceGroup("shared");

switch (set)
{
    case "data":
        Data();
        break;
    case "network":
        Network();
        break;
    case "ai":
        Ai();
        break;
    case "kusto":
        Kusto();
        break;
    default:
        Sandbox();
        break;
}

builder.Build().Run();

string Name(string key) => builder.Configuration[$"E2E:Existing:{key}"] is { Length: > 0 } name
    ? name
    : throw new InvalidOperationException($"Set E2E__Existing__{key} to the name in {sharedGroup}.");

// The image is built locally under the resource's name, so each set has its own.
IResourceBuilder<Aspire.Hosting.Dotnet.DotnetProjectResource> App() =>
    builder.AddDotnetProject($"reuse-{set}", "../../TestApi/TestApi.csproj")
        .WithHttpEndpoint()
        .WithExternalHttpEndpoints()
        .WithHttpHealthCheck("/");

void Data()
{
    var logs = builder.AddPulumiLogAnalyticsWorkspace("logs", group);
    var insights = builder.AddPulumiApplicationInsights("insights", group).WithLogAnalyticsWorkspace(logs);
    var postgres = builder.AddPulumiPostgreSQL("postgres", group);
    var cosmos = builder.AddPulumiCosmosDB("cosmos", group);
    var search = builder.AddPulumiSearch("search", group);
    var identity = builder.AddPulumiAzureUserAssignedIdentity("apps", group);

    if (!existing)
    {
        // What must still be there after the other stack is destroyed.
        postgres.AddDatabase("shareddb");
        cosmos.AddCosmosDatabase("sharedcosmosdb").AddContainer("keep", "/id");
        return;
    }

    logs.AsExisting(Name("Logs"), sharedGroup);
    insights.AsExisting(Name("Insights"), sharedGroup);
    postgres.AsExisting(Name("Postgres"), sharedGroup);
    cosmos.AsExisting(Name("Cosmos"), sharedGroup);
    search.AsExisting(Name("Search"), sharedGroup);
    identity.AsExisting(Name("Identity"), sharedGroup);

    // A component of this stack's own on the shared workspace.
    builder.AddPulumiApplicationInsights("own", group).WithLogAnalyticsWorkspace(logs);

    var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group)
        .WithAzureLogAnalyticsWorkspace(logs)
        .WithAcrPullIdentity(identity);

    var items = cosmos.AddCosmosDatabase("exdb").AddContainer("items", "/id");
    var appdb = postgres.AddDatabase("appdb");

    App().WithComputeEnvironment(environment)
        .WithReference(items)
        .WithReference(appdb)
        .WithReference(insights)
        .WithReference(search)
        .WithRoleAssignments(search, AzureSearchRole.SearchIndexDataContributor, AzureSearchRole.SearchServiceContributor)
        .WithEnvironment("E2E__IdentityPrincipalId", ReferenceExpression.Create($"{identity.Resource.PrincipalId}"))
        .WithEnvironment("E2E__Checks", "items,appdb,search,insights,identity");
}

void Network()
{
    var vnet = builder.AddPulumiVirtualNetwork("vnet", group, "10.0.0.0/16");
    var rules = builder.AddPulumiNetworkSecurityGroup("rules", group);
    var address = builder.AddPulumiPublicIPAddress("sharedip", group);
    var nat = builder.AddPulumiNatGateway("nat", group);
    var perimeter = builder.AddPulumiNetworkSecurityPerimeter("nsp", group);

    if (!existing)
    {
        rules.WithSecurityRule(new AzureSecurityRule
        {
            Name = "keep",
            Priority = 4000,
            Direction = SecurityRuleDirection.Inbound,
            Access = SecurityRuleAccess.Deny,
            SourceAddressPrefix = AzureServiceTags.Internet,
            DestinationPortRange = "3389",
        });
        vnet.AddSubnet("keep", "10.0.9.0/24").WithNetworkSecurityGroup(rules);
        // A documentation range, so that it lets nobody in.
        perimeter.WithAccessRule(new AzureNspAccessRule
        {
            Name = "keep",
            Direction = NetworkSecurityPerimeterAccessRuleDirection.Inbound,
            AddressPrefixes = { "203.0.113.0/24" },
        });
        return;
    }

    vnet.AsExisting(Name("Vnet"), sharedGroup);
    rules.AsExisting(Name("Rules"), sharedGroup);
    address.AsExisting(Name("Address"), sharedGroup);
    nat.AsExisting(Name("Nat"), sharedGroup);
    perimeter.AsExisting(Name("Perimeter"), sharedGroup);

    var subscription = builder.Configuration["E2E:SubscriptionId"] is { Length: > 0 } id
        ? id
        : throw new InvalidOperationException("Set E2E__SubscriptionId to the subscription you deploy to.");
    // A profile of this stack's own, since declaring the one the perimeter already has fails (#627).
    perimeter.ConfigureInfrastructure(infra => infra.Profile.Set("profileName", "existing"));
    perimeter.WithAccessRule(new AzureNspAccessRule
    {
        Name = "allow-my-subscription",
        Direction = NetworkSecurityPerimeterAccessRuleDirection.Inbound,
        Subscriptions = { subscription },
    });

    // The apps leave through a new NAT gateway that holds the shared address. A second subnet takes the shared gateway.
    var apps = vnet.AddSubnet("apps", "10.0.0.0/23")
        .WithNatGateway(builder.AddPulumiNatGateway("appsnat", group).WithPublicIPAddress(address))
        .WithNetworkSecurityGroup(rules)
        .AllowInbound(port: "80", from: "Internet")
        .AllowInbound(port: "443", from: "Internet")
        .AllowInbound(port: "31080", from: "Internet")
        .AllowInbound(port: "31443", from: "Internet")
        .DenyOutbound(port: "80", to: AzureServiceTags.Internet);
    vnet.AddSubnet("side", "10.0.3.0/24").WithNatGateway(nat);
    var endpoints = vnet.AddSubnet("endpoints", "10.0.2.0/24");

    var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group).WithDelegatedSubnet(apps);
    var storage = builder.AddPulumiStorage("storage", group);
    var blobs = storage.AddBlobs("blobs");
    var queues = storage.AddQueues("queues");
    endpoints.AddPrivateEndpoint(blobs);
    endpoints.AddPrivateEndpoint(builder.AddPulumiPrivateLinkTarget(
        "queue-link", ((IPulumiAzureResourceWithId)storage.Resource).IdExpression, "queue", "privatelink.queue.core.windows.net"));
    var vault = builder.AddPulumiAzureKeyVault("vault", group).WithNetworkSecurityPerimeter(perimeter);

    App().WithComputeEnvironment(environment)
        .WithReference(blobs)
        .WithReference(queues)
        .WithReference(vault)
        .WithEnvironment("E2E__Checks", "blobs,queues,vault,network");
}

void Ai()
{
    var openAI = builder.AddPulumiOpenAI("openai", group);
    var frontDoor = builder.AddPulumiFrontDoor("frontdoor", group);

    if (!existing)
    {
        openAI.AddDeployment("sharedchat", "gpt-5.4-mini", "2026-03-17")
            .WithProperties(d => { d.SkuName = "GlobalStandard"; d.SkuCapacity = 10; });
        return;
    }

    openAI.AsExisting(Name("OpenAI"), sharedGroup);
    frontDoor.AsExisting(Name("FrontDoor"), sharedGroup);
    var chat = openAI.AddDeployment("chat", "gpt-5.4-mini", "2026-03-17")
        .WithProperties(d => { d.SkuName = "GlobalStandard"; d.SkuCapacity = 10; });
    var embed = openAI.AddDeployment("embed", "text-embedding-3-small", "1")
        .WithProperties(d => { d.SkuName = "GlobalStandard"; d.SkuCapacity = 10; });

    var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group);
    var api = App().WithComputeEnvironment(environment)
        .WithReference(chat, connectionName: "llm")
        .WithReference(embed)
        .WithRoleAssignments(openAI, AzureOpenAIRole.CognitiveServicesOpenAIUser)
        .WithEnvironment("E2E__Checks", "llm,embed");
    frontDoor.WithOrigin(api);
}

void Kusto()
{
    // The smallest there is: one node, no SLA. It costs money every hour.
    var cluster = builder.AddPulumiKustoCluster("kusto", group);
    if (!existing)
    {
        cluster.WithSku("Dev(No SLA)_Standard_E2a_v4", "Basic", 1).AddReadWriteDatabase("shareddb");
        return;
    }

    cluster.AsExisting(Name("Kusto"), sharedGroup);
    var database = cluster.AddReadWriteDatabase("kustodb").WithCreationScript(".create-merge table Seeded (Id:string)");

    var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group);
    App().WithComputeEnvironment(environment)
        .WithReference(database)
        .WithEnvironment("E2E__Checks", "kustodb");
}

void Sandbox()
{
    var sandboxes = builder.AddPulumiSandboxGroup("sandboxes", group);
    if (!existing)
    {
        // The group makes its registry and its image pull identity, which holds AcrPull.
        sandboxes.WithSystemAssignedIdentity();
        return;
    }

    sandboxes.AsExisting(Name("Sandboxes"), sharedGroup)
        .WithAzureContainerRegistry(builder.AddPulumiAzureContainerRegistry("registry", group).AsExisting(Name("Registry"), sharedGroup))
        .WithAcrPullIdentity(builder.AddPulumiAzureUserAssignedIdentity("pull", group).AsExisting(Name("Identity"), sharedGroup));

    // An existing group takes no workload identity, so the app only checks that its egress is blocked.
    App().PublishAsAzureSandbox(new AzureSandboxOptions
    {
        Tier = AzureSandboxTier.Small,
        Endpoints = [new AzureSandboxEndpointOptions { Name = "http", Anonymous = true }],
    })
        .WithEnvironment("E2E__Checks", "egress");
}
