using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.ApplicationInsights;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.OperationalInsights;
using Sheridan.Aspire.Pulumi.Provisioning;
using Sheridan.Aspire.Pulumi.Azure.Storage;

// Resource groups, user-assigned identities, federated credentials, Log Analytics and Application Insights
// (#478, #480, #481). Two apps send their telemetry to a component each: "api" to one on the workspace that the
// whole app shares, "worker" to one with a workspace of its own.
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-platform", "dev");

var unique = builder.Configuration["E2E:UniqueName"];
if (unique is { Length: > 0 })
{
    stack.WithUniqueNames(unique);
}

// East US unless set. Some subscriptions can't create every resource there.
if (builder.Configuration["E2E:Location"] is { Length: > 0 } location)
{
    stack.WithConfig("location", location);
}

var group = builder.AddPulumiAzureResourceGroup("shared");

var environment = builder.AddPulumiAzureContainerAppEnvironment("env", group);
var storage = builder.AddPulumiStorage("storage", group).RunAsEmulator();
var blobs = storage.AddBlobs("blobs");

var api = App("api");
var worker = App("worker");

// Everything below has no local counterpart.
if (builder.ExecutionContext.IsPublishMode)
{
    // A group and an identity made beforehand: the app uses them and destroy leaves them.
    var existingGroupName = Required("E2E:ExistingGroup");
    var existingGroup = builder.AddPulumiAzureResourceGroup("existing").AsExisting(existingGroupName);
    var tenant = Required("E2E:TenantId");
    // Also part of the names pinned below.
    Required("E2E:UniqueName");

    // Settings on the group and on what goes in it.
    group.WithAzureName(AzureNameKind.ResourceGroup, $"e2e-platform-named-{unique}")
        .ConfigureInfrastructure(infra => infra.GetResource("shared").Set("tags.purpose", "e2e"));

    // Its own region, name and retention, shared by the environment and by a component.
    var logs = builder.AddPulumiLogAnalyticsWorkspace("logs", group)
        .WithLocation("centralus")
        .WithAzureName(AzureNameKind.LogAnalyticsWorkspace, $"e2e-platform-logs-{unique}")
        .ConfigureInfrastructure(infra => infra.OperationalInsightsWorkspace.Set("retentionInDays", 60));
    environment.WithAzureLogAnalyticsWorkspace(logs);

    var insights = builder.AddPulumiApplicationInsights("insights", group)
        .WithLogAnalyticsWorkspace(logs)
        .ConfigureInfrastructure(infra => infra.ApplicationInsightsComponent.Set("tags.purpose", "e2e"));
    // In the existing group, in another region, with a workspace of its own.
    var own = builder.AddPulumiApplicationInsights("own", existingGroup)
        .WithLocation("westus3")
        .ConfigureInfrastructure(infra => infra.ImplicitLogAnalyticsWorkspace!.Set("retentionInDays", 90));

    // The identity of both apps: it pulls their images and holds their roles.
    var identity = builder.AddPulumiAzureUserAssignedIdentity("apps", group)
        .WithAzureName(AzureNameKind.UserAssignedIdentity, $"e2e-platform-apps-{unique}")
        .ConfigureInfrastructure(infra => infra.GetResource("apps").Set("tags.purpose", "e2e"));
    environment.WithAcrPullIdentity(identity);

    // Identities that trust a token issuer outside Azure, which the api plays itself, so that it can sign in as them
    // with no secret: a new one, and the existing one. The issuer is read from an output of this stack.
    var issuer = ReferenceExpression.Create($"https://{api.Resource.Name}.{new PulumiOutputReference(environment.Resource, "envDefaultDomain")}");
    var federated = builder.AddPulumiAzureUserAssignedIdentity("federated", group)
        .WithLocation("westus2")
        .WithFederatedCredential("api", issuer, ReferenceExpression.Create($"e2e"))
        // A second one, which Azure only accepts after the first.
        .WithFederatedCredential("unused", "https://token.actions.githubusercontent.com", "repo:example/example:ref:refs/heads/none");
    var existing = builder.AddPulumiAzureUserAssignedIdentity("adopted", existingGroup)
        .AsExisting(Required("E2E:ExistingIdentity"))
        .WithFederatedCredential("api", issuer, ReferenceExpression.Create($"e2e"));

    api.WithReference(insights)
        .WithEnvironment("E2E__TenantId", tenant)
        .WithEnvironment("E2E__Issuer", issuer)
        .WithEnvironment("E2E__IdentityPrincipalId", ReferenceExpression.Create($"{identity.Resource.PrincipalId}"))
        .WithEnvironment("E2E__Federated__new__ClientId", ReferenceExpression.Create($"{federated.Resource.ClientId}"))
        .WithEnvironment("E2E__Federated__new__PrincipalId", ReferenceExpression.Create($"{federated.Resource.PrincipalId}"))
        .WithEnvironment("E2E__Federated__existing__ClientId", ReferenceExpression.Create($"{existing.Resource.ClientId}"))
        .WithEnvironment("E2E__Federated__existing__PrincipalId", ReferenceExpression.Create($"{existing.Resource.PrincipalId}"))
        .WithEnvironment("E2E__Checks", "blobs,insights,identity,federation");
    worker.WithReference(own).WithEnvironment("E2E__Checks", "blobs,insights,identity")
        .WithEnvironment("E2E__IdentityPrincipalId", ReferenceExpression.Create($"{identity.Resource.PrincipalId}"));
}
else
{
    api.WithEnvironment("E2E__Checks", "blobs");
    worker.WithEnvironment("E2E__Checks", "blobs");
}

builder.Build().Run();

IResourceBuilder<Aspire.Hosting.Dotnet.DotnetProjectResource> App(string name) =>
    builder.AddDotnetProject(name, "../../TestApi/TestApi.csproj")
        .WithHttpEndpoint()
        .WithExternalHttpEndpoints()
        .WithHttpHealthCheck("/")
        .WithComputeEnvironment(environment)
        .WithReference(blobs)
        .WaitFor(storage);

string Required(string key) =>
    builder.Configuration[key] is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"Set {key.Replace(":", "__", StringComparison.Ordinal)} to deploy this AppHost.");

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class PlatformAppHost;
