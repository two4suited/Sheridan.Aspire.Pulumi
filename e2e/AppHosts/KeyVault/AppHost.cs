using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Network;

// Deploy only: Key Vault has no emulator. AppHosts/NoLocal covers what a reference to it does locally.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-kv", "dev");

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

// Set Parameters__fromparameter. The other secret's parameter has no value: it comes from stack config.
var fromParameter = builder.AddParameter("fromparameter", secret: true);
var fromConfig = builder.AddParameter("fromconfig", secret: true);
var configSecret = builder.Configuration["E2E:ConfigSecret"] ?? "";
if (configSecret.Length > 0)
{
    stack.WithConfig("fromconfig", configSecret, secret: true);
}

// Default role, and the deployer's own.
var vault = builder.AddPulumiAzureKeyVault("vault", group)
    .WithDeployerRoleAssignments(AzureKeyVaultRole.KeyVaultSecretsOfficer);

// Read only by the app, so it gets a vault that nothing else grants more on.
var seeded = builder.AddPulumiAzureKeyVault("seeded", group)
    .AddSecret("from-parameter", fromParameter)
    .AddSecret("from-config", fromConfig);

var api = builder.AddDotnetProject("kv-api", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(vault)
    .WithReference(seeded)
    .WithRoleAssignments(seeded, AzureKeyVaultRole.KeyVaultSecretsUser)
    .WithEnvironment("E2E__Expected__from-parameter", fromParameter)
    // A parameter of its own, so that the value stays out of Pulumi.yaml.
    .WithEnvironment("E2E__Expected__from-config", builder.AddParameter("expectedfromconfig", () => configSecret, secret: true))
    .WithEnvironment("E2E__SecretRefs__0", seeded.GetSecret("from-parameter"))
    .WithEnvironment("E2E__SecretRefs__1", seeded.GetSecret("from-config"));
var checks = "vault,seeded,secretrefs";

// E2E__Existing__KeyVault names a vault made outside this stack, in the group E2E__Existing__Group, that
// already has a secret "preexisting".
if (builder.Configuration["E2E:Existing:KeyVault"] is { Length: > 0 } existing)
{
    var existingVault = builder.AddPulumiAzureKeyVault("vaultx", group)
        .AsExisting(existing, builder.Configuration["E2E:Existing:Group"])
        // Destroy deletes the secret through the vault, which needs a role: the vault outlives the stack.
        .WithDeployerRoleAssignments(AzureKeyVaultRole.KeyVaultSecretsOfficer)
        .AddSecret("added-to-existing", fromParameter);
    api.WithReference(existingVault)
        .WithEnvironment("E2E__SecretRefs__2", existingVault.GetSecret("added-to-existing"))
        .WithEnvironment("E2E__SecretRefs__3", existingVault.GetSecret("preexisting"));
    checks += ",vaultx";
}

// E2E__Private puts the app in a virtual network with private endpoints on the vaults made here.
if (builder.Configuration["E2E:Private"] == "true")
{
    var network = builder.AddPulumiVirtualNetwork("kv-vnet", group);
    environment.WithDelegatedSubnet(network.AddSubnet("apps", "10.0.0.0/23"));
    var endpoints = network.AddSubnet("endpoints", "10.0.2.0/24");
    endpoints.AddPrivateEndpoint(vault);
    endpoints.AddPrivateEndpoint(seeded);
}

api.WithEnvironment("E2E__Checks", checks);

builder.Build().Run();
