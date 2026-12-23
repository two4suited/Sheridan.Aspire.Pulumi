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
- `PublishAsExisting` / `AsExisting` use an existing server. A null resource group means the one configured with `WithResourceGroup` or `WithExistingResourceGroup`; generating the program fails when there is neither.
- Aliases: `AddPulumiAzureSqlServer`.
- `WithNetworkSecurityPerimeter(nsp)` (`Sheridan.Aspire.Pulumi.Azure.Network`) in Enforced mode, the default, sets `publicNetworkAccess: SecuredByPerimeter` on a server created here, so only the perimeter's access rules allow public traffic. Learning mode and existing resources are not modified; `ConfigureInfrastructure` overrides it. The database role deployment script then waits for the association, and needs an inbound perimeter rule that lets it reach the server (its IP address is unpredictable, so use a `Subscriptions` rule). See the [Network README](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#associating-resources-with-a-perimeter).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.Sql`](https://www.nuget.org/packages/Aspire.Hosting.Azure.Sql) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).
