# Sheridan.Aspire.Pulumi.Azure.PostgreSQL

Azure Database for PostgreSQL flexible server provisioned by Pulumi, a drop-in for `AddAzurePostgresFlexibleServer`.

`AddPulumiPostgreSQL` provisions a flexible server and the databases you add to it. Microsoft Entra authentication is used unless you call `WithPasswordAuthentication`.

## Install

```bash
dotnet add package Sheridan.Aspire.Pulumi.Azure.PostgreSQL
```

## Usage

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");

var rg = builder.AddPulumiAzureResourceGroup("shared");
var acaEnv = builder.AddPulumiAzureContainerAppEnvironment("aca-env", rg);   // Sheridan.Aspire.Pulumi.Azure.AppContainers

var postgres = builder.AddPulumiPostgreSQL("postgres", rg)
    .RunAsContainer();   // local Postgres for `aspire run`
var db = postgres.AddDatabase("appdb");

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithComputeEnvironment(acaEnv)
    .WithReference(db);

builder.Build().Run();
```

## Features

- `AddDatabase(name, databaseName?)` adds a database to the server.
- `WithPasswordAuthentication(userName?, password?)` switches to password authentication, see [Administrator login and password](#administrator-login-and-password); the connection strings are also stored in a Key Vault created for the server. An app that references the server or a database gets the connection string from a secret stack output, [passed as encrypted stack config](https://github.com/two4suited/Sheridan.Aspire.Pulumi/blob/main/src/Sheridan.Aspire.Pulumi/README.md#secret-outputs).
- `RunAsContainer` runs a local Postgres container in run mode. The server and its databases show the state of the container (`Running`, or `FailedToStart` when it fails or stops), and everything that references them waits for them.
- Alias: `AddPulumiAzurePostgresFlexibleServer`.

## Destroy

With Entra authentication the identity of each compute environment is a server administrator, and Azure can't remove one that owns objects in a database, such as the tables an app's migrations create (`AadAuthPrincipalDropFailed`). The databases of `AddDatabase` are created after the administrators, so `aspire destroy` deletes them first.

- A stack deployed with version 4.0.0 or earlier: run `aspire deploy` once with the newer version before `aspire destroy`, so that the stack records the new order. If a destroy has already failed, delete each database the app writes to (`az postgres flexible-server db delete --resource-group <group> --server-name <server> --name <database>`) and run it again.
- Removing only an environment's apps from the AppHost still fails in the same way while its identity owns tables: delete those databases first, or clear the role out of each of them by hand (`REASSIGN OWNED BY`, then `DROP OWNED BY` for its privileges), signed in as a Microsoft Entra administrator of your own.

## Administrator login and password

```csharp
var user = builder.AddParameter("pg-user");
var password = builder.AddParameter("pg-password", secret: true);

var rg = builder.AddPulumiAzureResourceGroup("shared");
builder.AddPulumiPostgreSQL("postgres", rg).WithPasswordAuthentication(user, password);
```

The values come from the parameters (user secrets, `Parameters__pg-password`, or the prompt). The password, and a login that is a secret parameter, are passed to Pulumi as encrypted stack config and never written to `Pulumi.yaml`. Otherwise Pulumi reads these config entries of the stack:

| | Parameter without a value | No parameter given |
| --- | --- | --- |
| Login | named after the parameter, for example `pgUser` | `<server>AdministratorLogin`, by default `pgadmin` |
| Password | named after the parameter, for example `pgPassword` | `<server>AdministratorPassword`, required |

Set them in the stack's ESC environment, or with `WithConfig("postgresAdministratorPassword", value, secret: true)` on the stack. A value set with `pulumi config set` is lost, because every publish and deploy writes the stack file again.

**Upgrading:** versions up to 3.7.0 ignored the parameters' values and only read the config entries. Now the value of a password parameter, and of a secret login parameter, is used instead of the config entry. A login set in the ESC environment or with `WithConfig` still wins over a parameter that isn't secret. Before you deploy an existing server, make sure that the login parameter has the login the server was created with (`az postgres flexible-server show --query administratorLogin`): Azure can't change it, so Pulumi would replace the server and its data.

## Availability zone

The server is created in availability zone 1, as in the official integration. A region or subscription without that zone refuses it (`AvailabilityZoneNotAvailable`). Pick another zone, or pass `null` to let Azure choose, before the first deploy:

```csharp
builder.AddPulumiPostgreSQL("postgres", rg)
    .ConfigureInfrastructure(infra => infra.PostgreSqlFlexibleServer.Set("availabilityZone", null));
```

## Existing resources

`AsExisting` / `PublishAsExisting` look the server up; databases and Entra administrators are still created, the firewall rule is not. With password authentication pass the server's own login and password to `WithPasswordAuthentication`. `RunAsExisting` uses the deployed one under `aspire run`. It is not available with password authentication.

```csharp
builder.AddPulumiPostgreSQL("pg", rg)
    .PublishAsExisting("sharedpg", "shared-rg")
    .RunAsExisting("sharedpg");
```

Parameters, resource groups and limits: [existing resources](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/existing-resources/).

## Learn more

- Mirrors the official [`Aspire.Hosting.Azure.PostgreSQL`](https://www.nuget.org/packages/Aspire.Hosting.Azure.PostgreSQL) integration, so moving from Bicep to Pulumi is a drop-in change in your AppHost.
- Stack, ESC and deploy setup: [repository README](https://github.com/two4suited/Sheridan.Aspire.Pulumi#readme).
- Customizing generated resources with `ConfigureInfrastructure`: [provisioning guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/provisioning/).
- Resource naming: [naming guide](https://brianpsheridan.com/Sheridan.Aspire.Pulumi/concepts/naming/).

## Private endpoint

A private endpoint turns public network access off. No firewall rule for Azure services is then created. See [private endpoint targets](https://github.com/two4suited/Sheridan.Aspire.Pulumi/tree/main/src/Sheridan.Aspire.Pulumi.Azure.Network#private-endpoint-targets).

```csharp
var rg = builder.AddPulumiAzureResourceGroup("shared");
var subnet = builder.AddPulumiVirtualNetwork("vnet", rg).AddSubnet("endpoints", "10.0.2.0/24");
var pg = builder.AddPulumiAzurePostgresFlexibleServer("pg", rg);
subnet.AddPrivateEndpoint(pg);
```
