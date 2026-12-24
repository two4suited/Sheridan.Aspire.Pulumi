# Sheridan.Aspire.Pulumi.Azure.ConnectorNamespace

Azure connector namespaces (preview) provisioned by Pulumi, a port of `Aspire.Hosting.Azure.ConnectorNamespace`.

`AddPulumiConnectorNamespace` provisions a connector gateway with connections, access policies and managed MCP server configs. azure-native has no `Microsoft.Web/connectorGateways` resource, so the namespace is a single `azure-native:resources:Deployment` (ARM template) with exactly the resource types, API version (`2026-05-01-preview`) and properties of the official Bicep.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.ConnectorNamespace
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

// Entra object id of the user who may use the connection and the tools, and the tenant id.
var ownerId = "11111111-1111-1111-1111-111111111111";
var tenantId = "22222222-2222-2222-2222-222222222222";

var rg = builder.AddPulumiAzureResourceGroup("shared");
var connectors = builder.AddPulumiConnectorNamespace("connectors", rg);
var office = connectors.AddConnection("office", "office365")
    .WithAccessPolicy("owner", new() { ObjectId = ownerId, TenantId = tenantId });

connectors.AddMcpServerConfig("mcp", new() { Description = "Mail tools" })
    .WithConnector("office365", office, new() { Operations = [new() { Name = "SendEmail" }] })
    .WithAccessPolicy("owner", new()   // required
    {
        ObjectId = ownerId, TenantId = tenantId, PrincipalType = AzureConnectorNamespaceMcpAccessPolicyPrincipalType.User,
    });

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithReference(office);   // {name}__connectorGatewayName / {name}__connectionName

builder.Build().Run();
```

## Features

- Outputs: `Id`, `Name`, `PrincipalId`, `TenantId`.
- `WithIdentityAccessPolicy(name, identity)` grants a Pulumi user-assigned identity access; MCP configs add `WithConnector` and `WithAccessPolicy` (each needs at least one access policy).
- `PublishAsExisting(name, resourceGroup)` / `AsExisting(...)` use an existing gateway; connection- and MCP-level `AsExisting` also work. A null resource group means the group given when the resource was added, which then has to be `AsExisting`; otherwise generating the program fails.
- `ConfigureInfrastructure` exposes the `Deployment` root and the template's `TemplateResources` / `Gateway` maps (ARM property names).

## Notes

- Provider gap: only a diff of the template is available, not per-resource diffs. Revisit when azure-native publishes the preview Microsoft.Web specs.
- Connections that use OAuth must still be consented in the portal after deployment, as with the Bicep version.
- Verified by comparing `aspire publish` output against the official Bicep, not by a deployment. The Aspire polyglot (ATS) exports are not ported.

## Parameters

`AsExisting` and `PublishAsExisting` also take parameters for the name and resource group, so each environment can name its own: see [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

```csharp
resource.AsExisting(builder.AddParameter("existing-name"), builder.AddParameter("existing-group"));
```

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.ConnectorNamespace`](https://www.nuget.org/packages/Aspire.Hosting.Azure.ConnectorNamespace) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
