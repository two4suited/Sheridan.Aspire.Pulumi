using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>
/// An Azure resource group that any number of <see cref="PulumiAzureResource"/>s are placed in: provisioned by Pulumi, or an
/// existing one (<c>AsExisting</c>).
/// </summary>
public sealed class PulumiAzureResourceGroupResource(string name) : Resource(name), IPulumiAzureNamed
{
    public IDictionary<(AzureNameKind Kind, string? Suffix), string> NameOverrides { get; } = new AzureNameOverrides();

    public PulumiStackResource? Stack { get; set; }

    public string? Location { get; set; }

    public string Id => PulumiAzureProgramExtensions.ToPulumiId(Name);

    /// <summary>The name given to <c>AsExisting</c>; null when Pulumi provisions the group.</summary>
    public string? ExistingResourceGroupName { get; internal set; }

    /// <summary>
    /// The name of an existing group, or a Pulumi reference to the provisioned one's (e.g. <c>${sharedRg.name}</c>), which is only
    /// valid within the stack it's provisioned in.
    /// </summary>
    public string NameExpression => ExistingResourceGroupName ?? $"${{{Id}.name}}";

    /// <summary>The Azure resource id of the group. For an existing group the program needs <c>AddClientConfig</c>.</summary>
    public string IdExpression => ExistingResourceGroupName is { } existing ? ExistingId(existing) : $"${{{Id}.id}}";

    internal static string ExistingId(string name) => $"/subscriptions/{PulumiAzureProgramExtensions.SubscriptionId}/resourceGroups/{name}";

    public async Task ContributeAsync(PulumiProgram program, PipelineStepContext context)
    {
        if (ExistingResourceGroupName is not null)
        {
            await PulumiExistingParameters.DeclareAsync(program, context, this).ConfigureAwait(false);
            // The group isn't in the program, but a callback can add to it, such as a lock.
            Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
            this.ThrowIfNameOverrideIsUnused();
            return;
        }
        var location = program.AddLocation(Location);
        var stack = context.Model.FindPulumiStack(this)
            ?? throw new InvalidOperationException($"Add a Pulumi stack with AddPulumiStack() (and bind '{Name}' with WithPulumiStack) to provision it.");
        program.AddInfraResource(Id, "azure-native:resources:ResourceGroup", new()
        {
            ["type"] = "azure-native:resources:ResourceGroup",
            ["properties"] = new Dictionary<string, object?>
            {
                ["location"] = location,
                ["resourceGroupName"] = this.NameFor(stack, AzureNameKind.ResourceGroup),
            },
        });
        program.Outputs[$"{Id}Name"] = NameExpression;
        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        this.ThrowIfNameOverrideIsUnused();
    }
}
