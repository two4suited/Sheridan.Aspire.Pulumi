using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Sheridan.Aspire.Pulumi.Azure.OperationalInsights;

/// <summary>
/// A Log Analytics workspace provisioned by Pulumi (azure-native). Mirrors <c>AzureLogAnalyticsWorkspaceResource</c>
/// from <c>Aspire.Hosting.Azure.OperationalInsights</c>: a PerGB2018 workspace tagged with
/// <c>aspire-resource-name</c>, exposing the workspace id and name as outputs.
/// </summary>
public sealed class LogAnalyticsWorkspaceResource(string name) : PulumiAzureResource(name), IPulumiExistingResource
{
    /// <summary>Name of an existing Log Analytics workspace (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, it is looked up instead of created.</summary>
    public string? ExistingWorkspaceName { get; internal set; }

    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingWorkspaceName = name;
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    /// <summary>Output reference for the workspace resource id (Bicep output <c>logAnalyticsWorkspaceId</c>).</summary>
    public PulumiOutputReference LogAnalyticsWorkspaceId => new(this, $"{Id}LogAnalyticsWorkspaceId");

    /// <summary>Output reference for the workspace name (Bicep output <c>name</c>).</summary>
    public PulumiOutputReference NameOutputReference => new(this, $"{Id}Name");

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string resourceGroup, string location)
    {
        if (ExistingWorkspaceName is { } existing)
            AddExistingLookup(program, Id, "azure-native:operationalinsights:getWorkspace", "Log Analytics workspace",
                new() { ["resourceGroupName"] = resourceGroup, ["workspaceName"] = existing });
        else
            program.AddInfraResource(Id, "azure-native:operationalinsights:Workspace", new()
        {
            ["type"] = "azure-native:operationalinsights:Workspace",
            ["properties"] = new Dictionary<string, object?>
            {
                ["workspaceName"] = NameFor(AzureNameKind.LogAnalyticsWorkspace),
                ["resourceGroupName"] = resourceGroup,
                ["location"] = location,
                ["sku"] = new Dictionary<string, object?> { ["name"] = "PerGB2018" },
                ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = Name },
            },
        });

        program.Outputs[$"{Id}LogAnalyticsWorkspaceId"] = $"${{{Id}.id}}";
        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";

        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        return Task.CompletedTask;
    }
}
