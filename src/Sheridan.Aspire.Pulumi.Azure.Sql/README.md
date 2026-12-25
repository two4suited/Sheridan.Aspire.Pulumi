# Sheridan.Aspire.Pulumi.Azure.Sql

Azure SQL Database provisioned by Pulumi, a drop-in for `AddAzureSqlServer`.

`AddPulumiSql` provisions a SQL server and the databases you add to it.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.Sql
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var sql = builder.AddPulumiSql("sql", rg)
    .WithFirewallRule("office", "203.0.113.0", "203.0.113.255");
var db = sql.AddDatabase("appdb");

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithReference(db);

builder.Build().Run();
```

## Run locally

`RunAsContainer` runs a SQL Server container under `aspire run` (Docker or Podman required) and creates the server's databases in it. The connection strings of the server and its databases then point at the container, and apps that reference them wait until it is ready. It has no effect in publish mode, so deployment is unchanged.

```csharp
var sql = builder.AddPulumiSql("sql", rg)
    .RunAsContainer(container => container.WithDataVolume());
var db = sql.AddDatabase("appdb");
```

The local server signs in with a SQL password, not Microsoft Entra, so an app must use the connection string it is given.

## Features

- `AddDatabase(name, databaseName?)`, `AddElasticPool(name, poolName?, sku = "GP_Gen5_2")` and `WithElasticPool(pool)`. A database in a pool takes its tier from the pool.
- A database outside a pool is a free-tier serverless database (`GP_S_Gen5_2`). `WithDefaultAzureSku()` on it lets Azure choose the SKU instead, which might not use the free offer: `sql.AddDatabase("appdb").WithDefaultAzureSku()`.
- `WithFirewallRule(name, startIp, endIp)` opens the server to an address range. The server also gets a rule `AllowAllAzureIps` that lets Azure services in, as in the official integration; a rule with that name replaces it.
- `PublishAsExisting` / `AsExisting` use an existing server. A null resource group means the group given when the resource was added, which then has to be `AsExisting`; otherwise generating the program fails. Databases and elastic pools added to it are created in the server's region. The `AllowAllAzureIps` rule the stack adds to an existing server is named `AllowAllAzureIps-<project>-<stack>`, beside whatever the server has. Up to 3.12 it was named `AllowAllAzureIps`: a stack that created that rule on an existing server replaces it on its next deployment, so anything else that relied on it needs a rule of its own. **No database users are created on an existing server**: see [below](#existing-servers-create-the-database-users-yourself).
- Aliases: `AddPulumiAzureSqlServer`.
- `AddPrivateEndpoint(sql)` from the Network package: see [Private endpoint](#private-endpoint).
- `WithNetworkSecurityPerimeter(nsp)` (`Sheridan.Aspire.Pulumi.Azure.Network`) in Enforced mode, the default, sets `publicNetworkAccess: SecuredByPerimeter` on a server created here, so only the perimeter's access rules allow public traffic. Learning mode and existing resources are not modified; `ConfigureInfrastructure` overrides it. The database role deployment script then waits for the association, and needs an inbound perimeter rule that lets it reach the server (its IP address is unpredictable, so use a `Subscriptions` rule). See the [Network README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#associating-resources-with-a-perimeter).

## Private endpoint

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var vnet = builder.AddPulumiVirtualNetwork("vnet", rg);                    // Sheridan.Aspire.Pulumi.Azure.Network
var endpoints = vnet.AddSubnet("endpoints", "10.0.1.0/24");

var sql = builder.AddPulumiSql("sql", rg);
endpoints.AddPrivateEndpoint(sql);
```

A server created here then has its public network access turned off (`SecuredByPerimeter` stays with an enforced perimeter) and gets no firewall rules, so `WithFirewallRule` is refused. Only what is in the virtual network can reach it: put the compute environment there too (see the [Network README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network)).

The script that creates the database users must be in the virtual network as well. When an app references the server, this is added, as the official integration does:

- a `/29` subnet (the highest free range of the network), delegated to Azure Container Instances, with a network security group;
- a storage account `<server>-store` (longer server names are shortened) with shared key access on, which the script service needs, and a private endpoint for its files;
- the `Storage File Data Privileged Contributor` role on that account for the server's admin identity.

Choose your own with `WithAdminDeploymentScriptSubnet(subnet)` (in the endpoint's virtual network, holding no private endpoints and delegated to nothing else) and `WithAdminDeploymentScriptStorage(storage)`. A storage account you pass gets shared key access turned on and, through the files endpoint, loses public network access. On an existing account, turn shared key access on yourself. The server, the network and both of these must be in one Pulumi stack, and the script runs in the network's region.

In an existing virtual network (`AsExisting`) no subnet is added automatically, because the subnets it already has are unknown and the range could overlap one. Generating the program fails until you add a subnet with a free range and pass it to `WithAdminDeploymentScriptSubnet`:

```csharp
var vnet = builder.AddPulumiVirtualNetwork("vnet", rg).AsExisting("shared-vnet", "network-rg");
var endpoints = vnet.AddSubnet("endpoints", "10.0.1.0/24");
var scripts = vnet.AddSubnet("sql-scripts", "10.0.2.0/29");

var sql = builder.AddPulumiSql("sql", rg).WithAdminDeploymentScriptSubnet(scripts);
endpoints.AddPrivateEndpoint(sql);
```

The automatic subnet takes the highest free range each time the program is generated, so adding a subnet or another server with an endpoint can move it, which Azure may refuse while the old one exists. Pin it with `WithAdminDeploymentScriptSubnet` before the first deployment if you expect more. To pin one later, give your subnet a range that is free, not the one in use: Azure refuses two overlapping subnets while the old one still exists.

Endpoints for one server in two virtual networks share one private DNS zone, so those networks need to be peered.

Removing the endpoint again removes all this on the next deployment. Azure sometimes refuses to delete the script subnet for a while after its containers are gone ([service association link](https://learn.microsoft.com/en-us/troubleshoot/azure/azure-container-instances/connectivity/cannot-delete-vnet-subnet)); wait and deploy again.

### Adding an endpoint to a server that is already deployed

Azure refuses to change firewall rules once public network access is off, and the deployment turns it off before it deletes the rules. So delete them first:

1. In the portal or with `az sql server firewall-rule delete`, delete all the server's firewall rules. From here until the deployment finishes, what connects from outside, the running apps included, may be refused. If a deployment already failed on this, turn public network access back on first.
2. In the folder with the generated `Pulumi.yaml` (`<output>/<stack resource name>/pulumi`; run `aspire publish` if you don't have it), run `pulumi refresh --stack <stack>`. With `WithOrganization` the stack is `<org>/<project>/<stack>`. With `WithLocalBackend`, set `PULUMI_BACKEND_URL` to that backend first, and `PULUMI_CONFIG_PASSPHRASE` if the stack has one.
3. Deploy.

## Existing servers: create the database users yourself

On a server created here, a deployment script makes the compute environment's managed identity a `db_owner` of each database the app references. The script runs as the server's admin identity, which an existing server doesn't have, so it is skipped. The databases are still created and the app still gets `Authentication="Active Directory Default"`, but it can't sign in until you add its identity.

After the first deploy, connect to each database as the server's Microsoft Entra admin and run this with the name of the managed identity the app runs as: its own if it has one (for example with `WithSandboxIdentity`), otherwise the compute environment's (for a Container Apps environment `aca-env` in app `my-app`, stack `dev`, it is `my-app-aca-env-mi-dev`):

```sql
CREATE USER [my-app-aca-env-mi-dev] FROM EXTERNAL PROVIDER;
ALTER ROLE db_owner ADD MEMBER [my-app-aca-env-mi-dev];
```

## Notes

- Not ported: `RunAsEmulator` (the Azure SQL Database preview container, which upstream added after 17.0.2).

## Existing resources

`AsExisting` / `PublishAsExisting` use it when publishing. `RunAsExisting` uses the deployed one under `aspire run`; it can't be combined with `RunAsContainer`.

```csharp
builder.AddPulumiSql("sql", rg)
    .PublishAsExisting("shared-sql", "shared-rg")
    .RunAsExisting("shared-sql");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.Sql`](https://www.nuget.org/packages/Aspire.Hosting.Azure.Sql) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
