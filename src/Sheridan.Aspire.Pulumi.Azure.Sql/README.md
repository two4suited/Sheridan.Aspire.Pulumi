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

var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env");   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var sql = builder.AddPulumiSql("sql")
    .WithFirewallRule("office", "203.0.113.0", "203.0.113.255");
var db = sql.AddDatabase("appdb");

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithReference(db);

builder.Build().Run();
```

## Features

- `AddDatabase(name, databaseName?)`, `AddElasticPool(name, poolName?, sku = "GP_Gen5_2")` and `WithElasticPool(pool)`. A database in a pool takes its tier from the pool.
- `WithFirewallRule(name, startIp, endIp)` opens the server to an address range. The server also gets a rule `AllowAllAzureIps` that lets Azure services in, as in the official integration; a rule with that name replaces it.
- `PublishAsExisting` / `AsExisting` use an existing server. A null resource group means the one configured with `WithResourceGroup` or `WithExistingResourceGroup`; generating the program fails when there is neither. **No database users are created on an existing server**: see [below](#existing-servers-create-the-database-users-yourself).
- Aliases: `AddPulumiAzureSqlServer`.
- `WithNetworkSecurityPerimeter(nsp)` (`Sheridan.Aspire.Pulumi.Azure.Network`) in Enforced mode, the default, sets `publicNetworkAccess: SecuredByPerimeter` on a server created here, so only the perimeter's access rules allow public traffic. Learning mode and existing resources are not modified; `ConfigureInfrastructure` overrides it. The database role deployment script then waits for the association, and needs an inbound perimeter rule that lets it reach the server (its IP address is unpredictable, so use a `Subscriptions` rule). See the [Network README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#associating-resources-with-a-perimeter).

## Existing servers: create the database users yourself

On a server created here, a deployment script makes the compute environment's managed identity a `db_owner` of each database the app references. The script runs as the server's admin identity, which an existing server doesn't have, so it is skipped. The databases are still created and the app still gets `Authentication="Active Directory Default"`, but it can't sign in until you add its identity.

After the first deploy, connect to each database as the server's Microsoft Entra admin and run this with the name of the managed identity the app runs as: its own if it has one (for example with `WithSandboxIdentity`), otherwise the compute environment's (for a Container Apps environment `aca-env` in app `my-app`, stack `dev`, it is `my-app-aca-env-mi-dev`):

```sql
CREATE USER [my-app-aca-env-mi-dev] FROM EXTERNAL PROVIDER;
ALTER ROLE db_owner ADD MEMBER [my-app-aca-env-mi-dev];
```

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.Sql`](https://www.nuget.org/packages/Aspire.Hosting.Azure.Sql) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
