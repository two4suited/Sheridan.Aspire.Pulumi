using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.ConnectorNamespace;

// A connector namespace (preview). E2E__OwnerObjectId and E2E__TenantId name who may use the connection and tools.
// Using a tool also needs consent to the connection in the portal, which a deployment can't give.
// E2E__Existing__Gateway and E2E__Existing__ResourceGroup use a gateway that is already there, and E2E__NoMcp=true leaves out the
// MCP server config, to see that a deploy deletes it.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-connect-e", "dev");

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

var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group);
var connectors = builder.AddPulumiConnectorNamespace("connectors", group);
if (builder.Configuration["E2E:Existing:Gateway"] is { Length: > 0 } existingGateway)
{
    connectors.AsExisting(existingGateway, builder.Configuration["E2E:Existing:ResourceGroup"]
        ?? throw new InvalidOperationException("Set E2E__Existing__ResourceGroup to the group of the existing gateway."));
}

var office = connectors.AddConnection("office", "office365");
var identity = builder.AddPulumiAzureUserAssignedIdentity("caller", group);
office.WithIdentityAccessPolicy("caller", identity);

var owner = builder.Configuration["E2E:OwnerObjectId"];
var tenant = builder.Configuration["E2E:TenantId"];
if (builder.ExecutionContext.IsPublishMode && (owner is not { Length: > 0 } || tenant is not { Length: > 0 }))
{
    throw new InvalidOperationException("Set E2E__OwnerObjectId and E2E__TenantId to deploy.");
}

if (owner is { Length: > 0 } && tenant is { Length: > 0 })
{
    office.WithAccessPolicy("owner", new() { ObjectId = owner, TenantId = tenant });
    if (builder.Configuration["E2E:NoMcp"] != "true")
    {
        connectors.AddMcpServerConfig("mcp", new() { Description = "Mail tools" })
            .WithConnector("office365", office, new() { Operations = [new() { Name = "GetEmailsV3" }] })
            .WithAccessPolicy("owner", new() { ObjectId = owner, TenantId = tenant, PrincipalType = AzureConnectorNamespaceMcpAccessPolicyPrincipalType.User });
    }
}

var api = builder.AddDotnetProject("api-connect-e", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment);

if (builder.ExecutionContext.IsPublishMode)
{
    api.WithReference(office);
}

builder.Build().Run();
