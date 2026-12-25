using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Provisioning;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>
/// <c>AddPulumiInfrastructure</c> and <c>GetOutput</c>. <see cref="Maps"/> is the sample of the docs and the Azure.Base README:
/// keep them in step.
/// </summary>
public sealed class InfrastructureResourceTests
{
    private static void Maps(PulumiAzureResourceInfrastructure infra)
    {
        var account = $"{infra.AspireResource.Id}Account";
        infra.AddResourceInGroup(account, "azure-native:maps:Account")
            .Set("accountName", infra.NameFor(AzureNameKind.CognitiveServicesAccount))
            .Set("kind", "Gen2")
            .Set("sku.name", "G2");
        infra.AddOutput("clientId", PulumiExpr.Ref(account, "properties.uniqueId"));
    }

    private static IResourceBuilder<ContainerResource> Model(IDistributedApplicationBuilder b)
    {
        b.AddPulumiStack("my-app", "dev");
        b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env"));
        return b.AddContainer("api", "nginx");
    }

    private static string Flat(string yaml) =>
        string.Join(' ', yaml.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public async Task Generates_the_resources_in_the_group_and_the_stack_output()
    {
        var yaml = Flat(await PublishRunner.YamlAsync(b =>
        {
            var api = Model(b);
            var maps = b.AddPulumiInfrastructure("maps", b.Rg("maps"), Maps);
            api.WithEnvironment("MAPS_CLIENT_ID", maps.GetOutput("clientId"));
        }));

        Assert.Contains("mapsAccount: type: azure-native:maps:Account properties: resourceGroupName: ${mapsRg.name} location: ${location} " +
            "tags: aspire-resource-name: maps accountName: my-app-maps-dev kind: Gen2 sku: name: G2", yaml);
        Assert.Contains("maps_clientId: ${mapsAccount.properties.uniqueId}", yaml);
    }

    [Fact]
    public async Task Applies_location_name_override_existing_group_secret_outputs_and_later_callbacks()
    {
        var yaml = Flat(await PublishRunner.YamlAsync(b =>
        {
            Model(b);
            var group = b.AddPulumiAzureResourceGroup("platform").AsExisting("platform-rg");
            b.AddPulumiInfrastructure("maps", group, Maps)
                .WithLocation("westeurope")
                .WithAzureName(AzureNameKind.CognitiveServicesAccount, "pinned")
                .ConfigureInfrastructure(infra =>
                {
                    infra.GetResource("mapsAccount").Set("sku.name", "G2b");
                    infra.AddOutput("id", PulumiExpr.Ref("mapsAccount", "id"));
                    infra.AddOutput("unique", PulumiExpr.Ref("mapsAccount", "properties.uniqueId"), secret: true);
                });
        }));

        Assert.Contains("resourceGroupName: platform-rg location: westeurope", yaml);
        Assert.Contains("accountName: pinned", yaml);
        Assert.Contains("name: G2b", yaml);
        Assert.Contains("maps_id: ${mapsAccount.id}", yaml);
        Assert.Contains("maps_unique: fn::secret: ${mapsAccount.properties.uniqueId}", yaml);
    }

    [Fact]
    public async Task A_child_resource_gets_no_location_and_another_infrastructure_can_read_an_output()
    {
        var yaml = Flat(await PublishRunner.YamlAsync(b =>
        {
            Model(b);
            var group = b.Rg("maps");
            var maps = b.AddPulumiInfrastructure("maps", group, Maps);
            b.AddPulumiInfrastructure("other", group, infra =>
                infra.AddResourceInGroup("creator", "azure-native:maps:Creator", regional: false)
                    .Set("accountName", maps.GetOutput("clientId"))
                    .Set("location", infra.Location)
                    .Set("properties.storageUnits", 1));
        }));

        Assert.Contains("creator: type: azure-native:maps:Creator properties: resourceGroupName: ${mapsRg.name} " +
            "accountName: ${mapsAccount.properties.uniqueId} location: ${location} properties: storageUnits: 1", yaml);
        Assert.DoesNotContain("aspire-resource-name: other", yaml);
    }

    [Fact]
    public async Task GetOutput_of_an_undeclared_output_fails_generation()
    {
        var (_, error) = await PublishRunner.PublishAsync(b =>
        {
            var api = Model(b);
            var maps = b.AddPulumiInfrastructure("maps", b.Rg("maps"), Maps);
            api.WithEnvironment("MAPS_CLIENT_ID", maps.GetOutput("clientID"));
        });

        Assert.NotNull(error);
        Assert.Contains("'clientID'", error.ToString());
        Assert.Contains("It declares: 'clientId'", error.ToString());
    }

    [Fact]
    public async Task WithEnvironment_gets_the_output_reference()
    {
        var builder = DistributedApplication.CreateBuilder();
        var maps = builder.AddPulumiInfrastructure("maps", builder.Rg("maps"), Maps);
        var api = builder.AddContainer("api", "nginx").WithEnvironment("MAPS_CLIENT_ID", maps.GetOutput("clientId"));

        var variables = new Dictionary<string, object>();
        var context = new EnvironmentCallbackContext(builder.ExecutionContext, api.Resource, variables);
        foreach (var callback in api.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>()) await callback.Callback(context);

        Assert.Equal("maps_clientId", Assert.IsType<PulumiOutputReference>(variables["MAPS_CLIENT_ID"]).OutputName);
    }

    [Fact]
    public void Output_reference_names_the_stack_output_and_rejects_bad_names()
    {
        var b = DistributedApplication.CreateBuilder();
        var stack = b.AddPulumiStack("my-app", "dev");
        var maps = b.AddPulumiInfrastructure("my-maps", b.Rg("maps"), Maps).WithPulumiStack(stack);

        Assert.Equal("myMaps_clientId", maps.GetOutput("clientId").OutputName);
        Assert.Same(stack.Resource, maps.GetOutput("clientId").Stack);
        Assert.Throws<ArgumentException>(() => maps.GetOutput("a.b"));
        Assert.Throws<ArgumentException>(() => maps.GetOutput(""));
    }

    private static readonly string ApiPath = TestProjects.Create("Infrastructure.Api.csproj");

    [Fact]
    public async Task The_sample_of_the_docs_publishes()
    {
        var yaml = Flat(await PublishRunner.YamlAsync(builder =>
        {
            builder.AddPulumiStack("my-app", "dev").WithOrganization("my-org");
            var rg = builder.AddPulumiAzureResourceGroup("shared");
            builder.AddPulumiAzureContainerAppEnvironment("env", rg);
            var maps = builder.AddPulumiInfrastructure("maps", rg, Maps);
            var api = builder.AddDotnetProject("api", ApiPath);
            if (builder.ExecutionContext.IsPublishMode)
                api.WithEnvironment("MAPS_CLIENT_ID", maps.GetOutput("clientId"));
        }));

        Assert.Contains("maps_clientId: ${mapsAccount.properties.uniqueId}", yaml);
        Assert.Contains("azure-native:app:ContainerApp", yaml);
    }

    [Fact]
    public async Task One_callback_serves_two_resources()
    {
        var yaml = Flat(await PublishRunner.YamlAsync(b =>
        {
            Model(b);
            var group = b.Rg("maps");
            b.AddPulumiInfrastructure("maps", group, Maps);
            b.AddPulumiInfrastructure("eu-maps", group, Maps).WithLocation("westeurope");
        }));

        Assert.Contains("mapsAccount: type: azure-native:maps:Account", yaml);
        Assert.Contains("euMapsAccount: type: azure-native:maps:Account", yaml);
        Assert.Contains("euMaps_clientId: ${euMapsAccount.properties.uniqueId}", yaml);
    }

    [Fact]
    public async Task A_duplicate_id_names_both_resources()
    {
        var (_, error) = await PublishRunner.PublishAsync(b =>
        {
            Model(b);
            var group = b.Rg("maps");
            b.AddPulumiInfrastructure("first", group, infra => infra.AddResourceInGroup("account", "azure-native:maps:Account"));
            b.AddPulumiInfrastructure("second", group, infra => infra.AddResourceInGroup("account", "azure-native:maps:Account"));
        });

        Assert.Contains("'second' can't add the resource 'account': resource 'first' (azure-native:maps:Account)", error?.ToString());
    }

    [Theory]
    [InlineData("random:RandomPassword")]
    [InlineData("maps")]
    public async Task A_short_type_token_is_rejected(string type)
    {
        var (_, error) = await PublishRunner.PublishAsync(b =>
        {
            Model(b);
            b.AddPulumiInfrastructure("maps", b.Rg("maps"), infra => infra.AddResource("password", type));
        });

        Assert.Contains("not a full type token", error?.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_output_declared_twice_fails(bool inConfigureInfrastructure)
    {
        var (_, error) = await PublishRunner.PublishAsync(b =>
        {
            Model(b);
            var maps = b.AddPulumiInfrastructure("maps", b.Rg("maps"), infra =>
            {
                Maps(infra);
                if (!inConfigureInfrastructure) infra.AddOutput("clientId", "other");
            });
            if (inConfigureInfrastructure) maps.ConfigureInfrastructure(infra => infra.AddOutput("clientId", "other"));
        });

        Assert.Contains("'maps' declares the output 'clientId' twice", error?.ToString());
    }

    [Fact]
    public async Task A_renamed_resource_gets_the_alias_that_the_pipeline_renames_by()
    {
        PulumiProgram? program = null;
        var yaml = Flat(await PublishRunner.YamlAsync(b =>
        {
            Model(b);
            b.AddPulumiInfrastructure("maps", b.Rg("maps"), Maps).ConfigureInfrastructure(infra =>
            {
                infra.GetResource("mapsAccount").RenamedFrom("account");
                program = infra.Program;
            });
        }));

        Assert.Contains("aliases: - urn:pulumi:${pulumi.stack}::${pulumi.project}::azure-native:maps:Account::account", yaml);
        var rename = Assert.Single(program!.PendingRenames(new HashSet<string> { "azure-native:maps:Account::account" }));
        Assert.Equal(("azure-native:maps:Account", "account", "mapsAccount"), rename);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RenamedFrom_throws_on_a_resource_with_a_parent(bool parentFirst)
    {
        var node = new PulumiInfrastructure(new PulumiProgram()).AddResource("child", "a:b:Child");

        var error = Assert.Throws<InvalidOperationException>(() => parentFirst
            ? node.SetOption("parent", "${group}").RenamedFrom("old")
            : node.RenamedFrom("old").SetOption("parent", "${group}"));

        Assert.Contains("<parent type>$a:b:Child::<old id>", error.Message);
    }

    [Fact]
    public void RenamedFrom_keeps_aliases_given_as_an_array()
    {
        var program = new PulumiProgram();
        new PulumiInfrastructure(program).AddResource("account", "a:b:Account")
            .SetOption("aliases", new[] { "urn:pulumi:${pulumi.stack}::${pulumi.project}::a:b:Account::first" })
            .RenamedFrom("second");

        var state = new HashSet<string> { "a:b:Account::first", "a:b:Account::second" };
        Assert.Equal(["first", "second"], program.PendingRenames(state).Select(r => r.OldName));
    }

    [Fact]
    public async Task Parameters_become_property_values_and_secrets_stay_out_of_the_program()
    {
        const string Secret = "s3cret-value-123";
        PulumiProgram? program = null;
        var yaml = Flat(await PublishRunner.YamlAsync(b =>
        {
            Model(b);
            b.Configuration["Parameters:kind"] = "Gen2";
            b.Configuration["Parameters:map-key"] = Secret;
            var kind = b.AddParameter("kind");
            var key = b.AddParameter("map-key", secret: true);
            var unset = b.AddParameter("map-sku");
            b.AddPulumiInfrastructure("maps", b.Rg("maps"), infra =>
            {
                infra.AddResourceInGroup("account", "azure-native:maps:Account")
                    .Set("kind", infra.AddParameter(kind))
                    .Set("sku.name", infra.AddParameter(unset))
                    .Set("tags.key", infra.AddParameter(key));
                program = infra.Program;
            });
        }));

        Assert.DoesNotContain(Secret, yaml);
        Assert.Contains("kind: Gen2", yaml);
        Assert.Contains("name: ${mapSku}", yaml);
        Assert.Contains("mapSku: type: string", yaml);
        Assert.Contains("key: ${aspireSecretmapKey}", yaml);
        Assert.Equal(Secret, program!.SecretValues["aspireSecretmapKey"]);
    }

    [Fact]
    public async Task An_app_of_another_stack_reads_an_output_after_that_stack_deploys()
    {
        DistributedApplicationModel? model = null;
        var yaml = Flat(await PublishRunner.YamlAsync(b =>
        {
            var data = b.AddPulumiStack("data", "dev");
            var apps = b.AddPulumiStack("apps", "dev");
            var maps = b.AddPulumiInfrastructure("maps", b.Rg("maps").WithPulumiStack(data), Maps).WithPulumiStack(data);
            var env = b.AddPulumiAzureContainerAppEnvironment("env", b.Rg("env").WithPulumiStack(apps)).WithPulumiStack(apps);
            b.AddContainer("api", "nginx").WithComputeEnvironment(env).WithEnvironment("MAPS_CLIENT_ID", maps.GetOutput("clientId"));
            b.Eventing.Subscribe<BeforeStartEvent>((e, _) => { model = e.Model; return Task.CompletedTask; });
        }));

        Assert.Contains("maps_clientId: ${mapsAccount.properties.uniqueId}", yaml);
        var appsStack = model!.Resources.OfType<PulumiStackResource>().Single(s => s.Name == "apps");
        var (_, before) = PulumiReferenceOrdering.LinkedStacks(model, new DistributedApplicationExecutionContext(DistributedApplicationOperation.Publish), appsStack);
        Assert.Equal("data", Assert.Single(before).Name);
    }

    [Fact]
    public async Task A_property_cannot_read_an_output_of_another_stack()
    {
        var (_, error) = await PublishRunner.PublishAsync(b =>
        {
            var data = b.AddPulumiStack("data", "dev");
            var other = b.AddPulumiStack("other", "dev");
            var maps = b.AddPulumiInfrastructure("maps", b.Rg("maps").WithPulumiStack(data), Maps).WithPulumiStack(data);
            b.AddPulumiInfrastructure("reader", b.Rg("reader").WithPulumiStack(other), infra =>
                infra.AddResourceInGroup("creator", "azure-native:maps:Creator", regional: false)
                    .Set("accountName", maps.GetOutput("clientId"))).WithPulumiStack(other);
        });

        Assert.Contains("which Pulumi YAML cannot express", error?.ToString());
    }
}
