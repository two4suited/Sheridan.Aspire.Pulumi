using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Aspire.Hosting;

internal static class TestResourceGroups
{
    /// <summary>
    /// The group <c>{resource}-rg</c>: it has the Pulumi name and the Azure name of the group that v3 created for the resource,
    /// which is the documented upgrade, so the assertions on <c>{resource}Rg</c> check that the program did not change.
    /// </summary>
    public static IResourceBuilder<PulumiAzureResourceGroupResource> Rg(this IDistributedApplicationBuilder builder, string resource)
    {
        var name = $"{resource}-rg";
        if (builder.Resources.OfType<PulumiAzureResourceGroupResource>().FirstOrDefault(g => g.Name == name) is { } existing)
            return builder.CreateResourceBuilder(existing);

        var group = builder.AddPulumiAzureResourceGroup(name);
        // With several stacks the group goes in the stack of its resource, which the tests only bind to the resource.
        builder.Eventing.Subscribe<BeforeStartEvent>((e, _) =>
        {
            group.Resource.Stack ??= e.Model.Resources.OfType<PulumiAzureResource>().FirstOrDefault(r => r.ResourceGroup == group.Resource)?.Stack;
            return Task.CompletedTask;
        });
        return group;
    }
}
