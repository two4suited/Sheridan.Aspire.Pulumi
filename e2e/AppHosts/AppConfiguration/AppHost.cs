using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.AppConfiguration;
using Sheridan.Aspire.Pulumi.Azure.Network;

var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-appconfig", "dev");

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

// E2E__EmulatorOptions keeps the emulator's data in a volume and serves it on a fixed port.
var appConfig = builder.AddPulumiAppConfiguration("appconfig", group).RunAsEmulator(emulator =>
{
    if (builder.Configuration["E2E:EmulatorOptions"] == "true")
    {
        emulator.WithDataVolume("e2e-appconfig-data").WithHostPort(28483).WithAnonymousAccess();
    }
});

var api = builder.AddDotnetProject("config-api", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/")
    .WithComputeEnvironment(environment)
    .WithReference(appConfig)
    .WaitFor(appConfig);

var checks = "appconfig";
if (builder.ExecutionContext.IsPublishMode)
{
    // A store of its own, so that the default Data Owner of the first can't cover for the reader role.
    var readOnly = builder.AddPulumiAppConfiguration("configro", group);
    api.WithReference(readOnly).WithRoleAssignments(readOnly, AzureAppConfigurationRole.AppConfigurationDataReader);
    checks += ",configro";

    // E2E__Existing__AppConfiguration names a store made outside this stack, in the group E2E__Existing__Group.
    if (builder.Configuration["E2E:Existing:AppConfiguration"] is { Length: > 0 } existing)
    {
        api.WithReference(builder.AddPulumiAppConfiguration("configx", group).AsExisting(existing, builder.Configuration["E2E:Existing:Group"]));
        checks += ",configx";
    }

    // E2E__Private puts the apps in a virtual network with private endpoints on the stores made here.
    if (builder.Configuration["E2E:Private"] == "true")
    {
        var network = builder.AddPulumiVirtualNetwork("config-vnet", group);
        environment.WithDelegatedSubnet(network.AddSubnet("apps", "10.0.0.0/23"));
        var endpoints = network.AddSubnet("endpoints", "10.0.2.0/24");
        endpoints.AddPrivateEndpoint(appConfig);
        endpoints.AddPrivateEndpoint(readOnly);
    }
}

api.WithEnvironment("E2E__Checks", checks);

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class AppConfigurationAppHost;
