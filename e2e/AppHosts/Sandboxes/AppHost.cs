using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Sandboxes;
using Sheridan.Aspire.Pulumi.Azure.Storage;

// Container Apps Sandboxes. E2E__GroupIdentity is system (default) or none. Locally the apps are ordinary projects.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-sbx-e", "dev");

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

var sandboxes = builder.AddPulumiSandboxGroup("sandboxes", group);
if (builder.Configuration["E2E:GroupIdentity"] == "none")
{
    sandboxes.WithNoManagedIdentity();
}
else
{
    sandboxes.WithSystemAssignedIdentity();
}

var blobs = builder.AddPulumiAzureStorage("storage", group).RunAsEmulator().AddBlobs("blobs");
var identity = builder.AddPulumiAzureUserAssignedIdentity("caller", group);

// Runs as a user-assigned identity, reaches the storage it references and nothing else.
var user = Sandbox("sbx-user-e", anonymous: true, "blobs,egress").WithSandboxIdentity(identity).WithReference(blobs);
// No identity of its own.
Sandbox("sbx-none-e", anonymous: true, "noidentity,egress").WithReference(blobs);
// A port that needs a sign-in.
Sandbox("sbx-private-e", anonymous: false, "egress").WithReference(blobs);

builder.Build().Run();

IResourceBuilder<Aspire.Hosting.Dotnet.DotnetProjectResource> Sandbox(string name, bool anonymous, string checks)
{
    var app = builder.AddDotnetProject(name, "../../TestApi/TestApi.csproj")
        .WithHttpEndpoint()
        .WithExternalHttpEndpoints()
        .WithHttpHealthCheck("/")
        .PublishAsAzureSandbox(new AzureSandboxOptions
        {
            Tier = AzureSandboxTier.Small,
            AutoSuspendEnabled = true,
            AutoSuspendInterval = TimeSpan.FromMinutes(10),
            Endpoints = [new AzureSandboxEndpointOptions { Name = "http", Anonymous = anonymous }],
        });
    // Locally nothing blocks egress and Azurite takes a key, so only the storage check means something.
    return app.WithEnvironment("E2E__Checks", builder.ExecutionContext.IsPublishMode ? checks : "blobs");
}

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class SandboxesAppHost;
