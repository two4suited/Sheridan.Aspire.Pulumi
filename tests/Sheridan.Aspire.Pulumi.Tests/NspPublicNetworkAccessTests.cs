using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.EventHubs;
using Sheridan.Aspire.Pulumi.Azure.KeyVault;
using Sheridan.Aspire.Pulumi.Azure.Network;
using Sheridan.Aspire.Pulumi.Azure.ServiceBus;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Sheridan.Aspire.Pulumi.Azure.Storage;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Enforced network security perimeter associations default publicNetworkAccess to SecuredByPerimeter (issue #263).</summary>
public sealed class NspPublicNetworkAccessTests
{
    private const string Secured = "SecuredByPerimeter";

    public static TheoryData<string, string?> Services => new()
    {
        // service, the publicNetworkAccess emitted without an Enforced association (null = property omitted)
        { "keyvault", null },
        { "storage", null },
        { "cosmos", null },
        { "eventhubs", "Enabled" },
        { "servicebus", "Enabled" },
        { "sql", "Enabled" },
    };

    [Theory]
    [MemberData(nameof(Services))]
    public async Task Enforced_association_secures_the_resource_by_perimeter(string service, string? _)
    {
        var (program, id) = await GenerateAsync(service, NetworkSecurityPerimeterAssociationAccessMode.Enforced);

        Assert.Equal(Secured, PublicNetworkAccess(program, id));
        Assert.Equal($"${{{id}.id}}", AssociationTarget(program));
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task Learning_association_leaves_the_default(string service, string? unchanged)
    {
        var (program, id) = await GenerateAsync(service, NetworkSecurityPerimeterAssociationAccessMode.Learning);

        Assert.Equal(unchanged, PublicNetworkAccess(program, id));
        Assert.Equal($"${{{id}.id}}", AssociationTarget(program));
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task No_association_leaves_the_default(string service, string? unchanged)
    {
        var (program, id) = await GenerateAsync(service, mode: null);

        Assert.Equal(unchanged, PublicNetworkAccess(program, id));
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task ConfigureInfrastructure_overrides_the_default(string service, string? _)
    {
        var (program, id) = await GenerateAsync(service, NetworkSecurityPerimeterAssociationAccessMode.Enforced, configure: true);

        Assert.Equal("Disabled", PublicNetworkAccess(program, id));
    }

    [Theory]
    [InlineData("keyvault", "${targetExisting.id}")]
    [InlineData("storage", "${target.id}")]
    [InlineData("eventhubs", "${target.id}")]
    [InlineData("servicebus", "${target.id}")]
    [InlineData("sql", "${targetExisting.id}")]
    public async Task Existing_resources_are_associated_but_not_modified(string service, string idExpression)
    {
        var (program, _) = await GenerateAsync(service, NetworkSecurityPerimeterAssociationAccessMode.Enforced, existing: true);

        Assert.Equal(idExpression, AssociationTarget(program));
        Assert.DoesNotContain("publicNetworkAccess", program.ToYaml("p", "d"));
    }

    [Theory]
    [InlineData(NetworkSecurityPerimeterAssociationAccessMode.Enforced, true)]
    [InlineData(NetworkSecurityPerimeterAssociationAccessMode.Learning, false)]
    public async Task Sql_role_script_waits_for_an_enforced_association(NetworkSecurityPerimeterAssociationAccessMode mode, bool waits)
    {
        var (program, _) = await GenerateAsync("sql", mode, withApp: true);

        var script = ResourcesOfType(program, "azure-native:resources:AzurePowerShellScript").Single();
        var dependsOn = (IEnumerable<object?>)((IDictionary<string, object?>)script.Value["options"]!)["dependsOn"]!;
        var association = ResourcesOfType(program, "azure-native:network:NspAssociation").Single().Key;
        Assert.Equal(waits, dependsOn.Contains($"${{{association}}}"));
    }

    [Theory]
    [InlineData("storage")]
    [InlineData("sql")]
    public async Task Perimeter_on_another_stack_is_rejected(string service)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GenerateAsync(service, NetworkSecurityPerimeterAssociationAccessMode.Enforced, otherStack: true));

        Assert.Contains("same Pulumi stack", error.Message);
    }

    // ---- helpers -----------------------------------------------------------------------------------------------------------

    /// <summary>Builds a model with the service (optionally associated with a perimeter) and generates the whole program.</summary>
    private static async Task<(PulumiProgram Program, string Id)> GenerateAsync(
        string service, NetworkSecurityPerimeterAssociationAccessMode? mode,
        bool configure = false, bool existing = false, bool withApp = false, bool otherStack = false)
    {
        var builder = DistributedApplication.CreateBuilder();
        var stack = builder.AddPulumiStack("s", "dev");
        var nsp = builder.AddPulumiNetworkSecurityPerimeter("nsp", builder.Rg("nsp"));
        nsp.WithPulumiStack(otherStack ? builder.AddPulumiStack("other", "dev") : stack);
        nsp.Resource.ResourceGroup!.Stack = nsp.Resource.Stack;

        void Associate<T>(IResourceBuilder<T> target) where T : PulumiAzureResource, IPulumiAzureResourceWithId
        {
            target.Resource.Stack = stack.Resource;
            target.Resource.ResourceGroup!.Stack = stack.Resource;
            if (mode is { } m) target.WithNetworkSecurityPerimeter(nsp, m);
        }

        const string Name = "target";
        switch (service)
        {
            case "keyvault":
                var kv = builder.AddPulumiAzureKeyVault(Name, builder.Rg(Name));
                if (existing) kv.PublishAsExisting("kv", "rg-x");
                if (configure) kv.ConfigureInfrastructure(i => i.KeyVaultService.Set("properties.publicNetworkAccess", "Disabled"));
                Associate(kv);
                break;
            case "storage":
                var st = builder.AddPulumiStorage(Name, builder.Rg(Name));
                if (existing) st.PublishAsExisting("st", "rg-x");
                if (configure) st.ConfigureInfrastructure(i => i.StorageAccount.Set("publicNetworkAccess", "Disabled"));
                Associate(st);
                break;
            case "cosmos":
                var cosmos = builder.AddPulumiCosmosDB(Name, builder.Rg(Name));
                if (configure) cosmos.ConfigureInfrastructure(i => i.CosmosDBAccount.Set("publicNetworkAccess", "Disabled"));
                Associate(cosmos);
                break;
            case "eventhubs":
                var eh = builder.AddPulumiEventHubs(Name, builder.Rg(Name));
                if (existing) eh.PublishAsExisting("eh", "rg-x");
                if (configure) eh.ConfigureInfrastructure(i => i.EventHubsNamespace.Set("publicNetworkAccess", "Disabled"));
                Associate(eh);
                break;
            case "servicebus":
                var sb = builder.AddPulumiServiceBus(Name, builder.Rg(Name));
                if (existing) sb.PublishAsExisting("sb", "rg-x");
                if (configure) sb.ConfigureInfrastructure(i => i.ServiceBusNamespace.Set("publicNetworkAccess", "Disabled"));
                Associate(sb);
                break;
            case "sql":
                var sql = builder.AddPulumiAzureSqlServer(Name, builder.Rg(Name));
                var db = sql.AddDatabase("db");
                if (existing) sql.PublishAsExisting("sql", "rg-x");
                if (configure) sql.ConfigureInfrastructure(i => i.SqlServer.Set("publicNetworkAccess", "Disabled"));
                Associate(sql);
                if (withApp)
                {
                    var env = builder.AddPulumiAzureContainerAppEnvironment("aca", builder.Rg("aca"));
                    env.Resource.Stack = stack.Resource;
                    builder.AddContainer("api", "image").WithReference(db).Resource.Annotations
                        .Add(new DeploymentTargetAnnotation(env.Resource) { ComputeEnvironment = env.Resource });
                }
                break;
        }

        var model = new DistributedApplicationModel(builder.Resources);
        var context = new PipelineStepContext
        {
            PipelineContext = new PipelineContext(model, new DistributedApplicationExecutionContext(DistributedApplicationOperation.Publish),
                new ServiceCollection().BuildServiceProvider(), NullLogger.Instance, CancellationToken.None),
            ReportingStep = null!,
        };

        // The app environment is left out of the program: only the service and the perimeter are under test.
        var program = new PulumiProgram();
        var target = builder.Resources.OfType<IPulumiProgramContributor>().Single(r => r.Name == Name);
        await target.ContributeAsync(program, context);
        await nsp.Resource.ContributeAsync(program, context);
        await ((PulumiAzureResource)target).ResourceGroup!.ContributeAsync(program, context);
        await nsp.Resource.ResourceGroup!.ContributeAsync(program, context);
        // With the app, the program refers to the environment that is left out.
        if (!withApp) Assert.Empty(SchemaCheck.Problems(program.ToYaml("test", "")));
        return (program, Name);
    }

    private static IEnumerable<KeyValuePair<string, IDictionary<string, object?>>> ResourcesOfType(PulumiProgram program, string type) =>
        program.Resources
            .Select(kv => KeyValuePair.Create(kv.Key, (IDictionary<string, object?>)kv.Value!))
            .Where(kv => (string?)kv.Value["type"] == type);

    private static IDictionary<string, object?> Properties(IDictionary<string, object?> resource) =>
        (IDictionary<string, object?>)resource["properties"]!;

    private static object? PublicNetworkAccess(PulumiProgram program, string id)
    {
        var properties = Properties((IDictionary<string, object?>)program.Resources[id]!);
        // Key Vault nests its settings in a second 'properties' object.
        if (properties.TryGetValue("properties", out var nested)) properties = (IDictionary<string, object?>)nested!;
        return properties.TryGetValue("publicNetworkAccess", out var value) ? value : null;
    }

    private static object? AssociationTarget(PulumiProgram program)
    {
        var association = ResourcesOfType(program, "azure-native:network:NspAssociation").Single().Value;
        return ((IDictionary<string, object?>)Properties(association)["privateLinkResource"]!)["id"];
    }
}
