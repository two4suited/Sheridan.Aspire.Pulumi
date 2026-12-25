using System.Text.Json.Nodes;
using System.Diagnostics;
using Sheridan.Aspire.Pulumi;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>The infrastructure/app split that drives the provision pass of a deploy (see PulumiProgram.GetInfrastructureTargets).</summary>
public sealed class ProgramSplitTests
{
    private static Dictionary<string, object?> Res(string type, Dictionary<string, object?>? props = null, Dictionary<string, object?>? options = null)
    {
        var d = new Dictionary<string, object?> { ["type"] = type };
        if (props is not null) d["properties"] = props;
        if (options is not null) d["options"] = options;
        return d;
    }

    [Fact]
    public void Resources_are_infrastructure_by_default()
    {
        var p = new PulumiProgram();
        p.Resources["cosmos"] = Res("azure-native:cosmosdb:DatabaseAccount"); // set directly, like integrations that never call AddInfraResource
        p.AddInfraResource("env", "azure-native:app:ManagedEnvironment", Res("azure-native:app:ManagedEnvironment"));
        p.AddAppResource("apiApp", Res("azure-native:app:ContainerApp", new() { ["environmentId"] = "${env.id}" }));

        var targets = p.GetInfrastructureTargets().Select(t => t.Name).Order().ToList();
        Assert.Equal(["cosmos", "env"], targets);
        Assert.True(p.HasApps);
    }

    [Fact]
    public void Resources_that_reference_an_app_are_not_targeted_even_transitively()
    {
        var p = new PulumiProgram();
        p.Resources["storage"] = Res("azure-native:storage:StorageAccount");
        p.AddAppResource("webApp", Res("azure-native:web:WebApp"));
        p.Resources["webRole"] = Res("azure-native:authorization:RoleAssignment", new() { ["principalId"] = "${webApp.identity.principalId}" });
        p.Resources["webRoleLock"] = Res("azure-native:authorization:ManagementLockByScope", options: new() { ["dependsOn"] = new List<object?> { "${webRole}" } });
        p.Resources["literal"] = Res("azure-native:resources:ResourceGroup", new() { ["name"] = "$${webApp}" }); // escaped, not a reference

        Assert.Equal(["literal", "storage"], p.GetInfrastructureTargets().Select(t => t.Name).Order());
    }

    [Fact]
    public void App_scope_marks_new_resources_as_apps_but_keeps_explicit_infrastructure()
    {
        var p = new PulumiProgram();
        p.AddInfraResource("cluster", "azure-native:containerservice:ManagedCluster", Res("azure-native:containerservice:ManagedCluster"));
        using (p.BeginAppScope())
        {
            p.AddInfraResource("identity", "azure-native:managedidentity:UserAssignedIdentity", Res("azure-native:managedidentity:UserAssignedIdentity"));
            p.Resources["provider"] = Res("pulumi:providers:kubernetes");
            p.Resources["deployment"] = Res("kubernetes:apps/v1:Deployment");
        }

        Assert.Equal(["cluster", "identity"], p.GetInfrastructureTargets().Select(t => t.Name).Order());
        Assert.True(p.HasApps);
    }

    [Fact]
    public void Program_without_apps_has_no_provision_pass()
    {
        var p = new PulumiProgram();
        p.Resources["rg"] = Res("azure-native:resources:ResourceGroup");
        Assert.False(p.HasApps);
    }

    /// <summary>
    /// Runs the real pulumi CLI against a local file backend (no cloud credentials): a targeted 'up' of only the
    /// infrastructure must record the outputs the apps need, leave app outputs unset, and a later full 'up' must create the app.
    /// </summary>
    [PulumiCliFact]
    public async Task Targeted_provision_pass_makes_infrastructure_outputs_available_before_the_apps_exist()
    {
        var p = new PulumiProgram();
        p.Resources["storage"] = Res("random:index/randomId:RandomId", new() { ["byteLength"] = 4 });
        p.Resources["cosmos"] = Res("random:index/randomId:RandomId", new() { ["byteLength"] = 4 });
        p.AddAppResource("apiApp", Res("random:index/randomId:RandomId", new() { ["byteLength"] = 4, ["keepers"] = new Dictionary<string, object?> { ["s"] = "${storage.hex}" } }));
        p.Outputs["storageEndpoint"] = "${storage.hex}";
        p.Outputs["cosmosEndpoint"] = "${cosmos.hex}";
        p.Outputs["apiFqdn"] = "${apiApp.hex}";

        var dir = Directory.CreateTempSubdirectory("pulumi-split-").FullName;
        var backend = Directory.CreateTempSubdirectory("pulumi-state-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "Pulumi.yaml"), p.ToYaml("split", "test"));
            var env = new Dictionary<string, string>
            {
                ["PULUMI_BACKEND_URL"] = "file://" + backend,
                ["PULUMI_CONFIG_PASSPHRASE"] = "x",
                ["PULUMI_SKIP_UPDATE_CHECK"] = "true",
            };
            await Pulumi(dir, env, "stack", "init", "dev");

            var args = new List<string> { "up", "--yes", "--skip-preview", "--non-interactive" };
            foreach (var (type, name) in p.GetInfrastructureTargets())
                args.AddRange(["--target", $"urn:pulumi:dev::split::{type}::{name}"]);
            await Pulumi(dir, env, args.ToArray());

            Assert.True(await IsAvailable(dir, env, "storageEndpoint"));
            Assert.True(await IsAvailable(dir, env, "cosmosEndpoint"));
            Assert.False(await IsAvailable(dir, env, "apiFqdn")); // the app is not created yet

            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");
            Assert.True(await IsAvailable(dir, env, "apiFqdn"));
        }
        finally
        {
            Directory.Delete(dir, true);
            Directory.Delete(backend, true);
        }
    }

    [Fact]
    public void Provision_program_is_the_full_program_unless_infrastructure_depends_on_an_app()
    {
        var p = new PulumiProgram();
        p.Resources["storage"] = Res("azure-native:storage:StorageAccount");
        p.AddAppResource("apiApp", Res("azure-native:app:ContainerApp", new() { ["storage"] = "${storage.name}" }));
        p.Outputs["apiFqdn"] = "${apiApp.configuration.ingress.fqdn}";

        Assert.Empty(p.GetDeferredResources());
        Assert.Null(p.ToProvisionYaml("split", "test"));
    }

    [Fact]
    public void Provision_program_omits_infrastructure_that_depends_on_an_app_and_everything_referencing_it()
    {
        var p = new PulumiProgram();
        p.Resources["storage"] = Res("azure-native:storage:StorageAccount");
        p.AddAppResource("apiApp", Res("azure-native:app:ContainerApp"));
        p.AddAppResource("workerApp", Res("azure-native:app:ContainerApp", new() { ["gateway"] = "${backend.name}" })); // an app that needs deferred infrastructure
        p.AddInfraResource("backend", "azure-native:apimanagement:Backend", Res("azure-native:apimanagement:Backend", new() { ["url"] = "https://${apiApp.configuration.ingress.fqdn}" }));
        p.Resources["policy"] = Res("azure-native:apimanagement:ApiPolicy", options: new() { ["dependsOn"] = new List<object?> { "${backend}" } });
        p.Variables["backendUrl"] = "${backend.url}";
        p.Variables["storageName"] = "${storage.name}";
        p.Outputs["storageOut"] = "${storageName}";
        p.Outputs["apiFqdn"] = "${apiApp.configuration.ingress.fqdn}";
        p.Outputs["backendId"] = "${backend.id}";
        p.Outputs["backendUrlOut"] = "${backendUrl}";
        p.Outputs["workerId"] = "${workerApp.id}";

        Assert.Equal(["backend", "policy"], p.GetDeferredResources().Order());
        Assert.Equal(["storage"], p.GetInfrastructureTargets().Select(t => t.Name));

        var yaml = p.ToProvisionYaml("split", "test")!;
        foreach (var kept in new[] { "  storage:", "  apiApp:", "  storageName:", "  storageOut:", "  apiFqdn:" }) // apps stay: they are just not targeted
            Assert.Contains(kept, yaml);
        foreach (var gone in new[] { "backend:", "policy:", "workerApp:", "backendUrl:", "backendId:", "backendUrlOut:", "workerId:", "${backend" })
            Assert.DoesNotContain(gone, yaml);

        var full = p.ToYaml("split", "test");
        foreach (var kept in new[] { "  backend:", "  policy:", "  workerApp:", "  backendUrl:", "  backendId:", "  workerId:" })
            Assert.Contains(kept, full);
    }

    [Fact]
    public void Infrastructure_that_reaches_an_app_through_a_variable_is_deferred()
    {
        var p = new PulumiProgram();
        p.Resources["storage"] = Res("azure-native:storage:StorageAccount");
        p.AddAppResource("apiApp", Res("azure-native:app:ContainerApp"));
        p.Variables["apiHost"] = "${apiApp.configuration.ingress.fqdn}";
        p.Resources["backend"] = Res("azure-native:apimanagement:Backend", new() { ["url"] = "https://${apiHost}" });

        Assert.Equal(["backend"], p.GetDeferredResources());
        Assert.Equal(["storage"], p.GetInfrastructureTargets().Select(t => t.Name));
        var yaml = p.ToProvisionYaml("split", "test")!;
        Assert.DoesNotContain("apiHost", yaml);
        Assert.DoesNotContain("backend:", yaml);
        Assert.Contains("  apiApp:", yaml);
    }

    /// <summary>
    /// Issue #204, against the real pulumi CLI: infrastructure that reads a nested property of an app (an API Management
    /// backend on a container app's ingress FQDN) cannot be evaluated before the app exists, even when it is not targeted.
    /// The provision pass must succeed without it, the deploy pass must create it, and a later provision pass (a redeploy)
    /// must not delete it.
    /// </summary>
    [PulumiCliFact]
    public async Task Provision_pass_succeeds_when_infrastructure_reads_a_nested_property_of_an_app_that_does_not_exist_yet()
    {
        const string Random = "random:index/randomId:RandomId";
        var p = new PulumiProgram();
        p.Resources["storage"] = Res(Random, new() { ["byteLength"] = 4 });
        p.Resources["literalBackend"] = Res(Random, new() { ["byteLength"] = 4, ["prefix"] = "https://example.com" });
        p.AddAppResource("apiApp", Res(Random, new() { ["byteLength"] = 4, ["keepers"] = new Dictionary<string, object?> { ["fqdn"] = "api.example" } }));
        p.AddInfraResource("backend", Random, Res(Random, new() { ["byteLength"] = 4, ["prefix"] = "https://${apiApp.keepers.fqdn}/${storage.hex}" }));
        p.Resources["policy"] = Res(Random, new() { ["byteLength"] = 4, ["prefix"] = "${storage.hex}" }, new() { ["dependsOn"] = new List<object?> { "${backend}" } });
        p.Outputs["storageEndpoint"] = "${storage.hex}";
        p.Outputs["backendUrl"] = "${backend.prefix}";

        var dir = Directory.CreateTempSubdirectory("pulumi-split-").FullName;
        var backend = Directory.CreateTempSubdirectory("pulumi-state-").FullName;
        try
        {
            var program = Path.Combine(dir, "Pulumi.yaml");
            var env = new Dictionary<string, string>
            {
                ["PULUMI_BACKEND_URL"] = "file://" + backend,
                ["PULUMI_CONFIG_PASSPHRASE"] = "x",
                ["PULUMI_SKIP_UPDATE_CHECK"] = "true",
            };
            await File.WriteAllTextAsync(program, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "stack", "init", "dev");

            Assert.Equal(["literalBackend", "storage"], p.GetInfrastructureTargets().Select(t => t.Name).Order());
            var provision = new List<string> { "up", "--yes", "--skip-preview", "--non-interactive" };
            foreach (var (type, name) in p.GetInfrastructureTargets())
                provision.AddRange(["--target", $"urn:pulumi:dev::split::{type}::{name}"]);

            // Control: with the full program, the same targeted update fails on older CLI versions although the backend is not
            // targeted. Newer ones (3.277.0) evaluate the missing property as unknown instead, and must record it as such.
            var failure = await Record.ExceptionAsync(() => Pulumi(dir, env, provision.ToArray()));
            if (failure is not null)
                Assert.Contains("receiver must be a list or object, not nil", failure.Message);
            else
                Assert.False(await IsAvailable(dir, env, "backendUrl"));
            await Pulumi(dir, env, "destroy", "--yes", "--skip-preview", "--non-interactive"); // back to a first deploy

            // Provision pass, first deploy.
            await File.WriteAllTextAsync(program, p.ToProvisionYaml("split", "test"));
            await Pulumi(dir, env, provision.ToArray());
            var urns = await Pulumi(dir, env, "stack", "--show-urns");
            Assert.Contains("::storage", urns);
            Assert.Contains("::literalBackend", urns);
            Assert.DoesNotContain("::apiApp", urns);
            Assert.DoesNotContain("::backend", urns);
            Assert.True(await IsAvailable(dir, env, "storageEndpoint"));

            // Deploy pass: the full program creates the app, then the backend and the policy that depend on it.
            await File.WriteAllTextAsync(program, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");
            Assert.StartsWith("https://api.example/", (await Pulumi(dir, env, "stack", "output", "backendUrl")).Trim());

            // Control (issue #228): a redeploy's provision pass with the reduced program and without targeting the app-dependent
            // resources, which are in state, makes Pulumi refuse to delete them.
            await File.WriteAllTextAsync(program, p.ToProvisionYaml("split", "test"));
            var refusal = await Assert.ThrowsAnyAsync<Exception>(() => Pulumi(dir, env, provision.ToArray()));
            Assert.Contains("will be destroyed but was not specified in --target list", refusal.Message);

            // Redeploy, apps in state: the planner keeps the full program and targets the app-dependent resources.
            async Task<string> Redeploy()
            {
                var state = PulumiExtensions.ParseStateResources(await Pulumi(dir, env, "stack", "export"));
                var plan = p.PlanProvision("split", "test", state);
                var args = provision.ToList();
                foreach (var (type, name) in plan.ExtraTargets) args.AddRange(["--target", $"urn:pulumi:dev::split::{type}::{name}"]);
                await File.WriteAllTextAsync(program, plan.ProvisionYaml ?? p.ToYaml("split", "test"));
                await Pulumi(dir, env, args.ToArray());
                return await Pulumi(dir, env, "stack", "--show-urns");
            }
            urns = await Redeploy();
            foreach (var name in new[] { "storage", "literalBackend", "apiApp", "backend", "policy" })
                Assert.Contains($"::{name}", urns);

            // Redeploy, the app is missing from state while its dependents are still there: they are kept as they are (issue
            // #425) until the deploy pass, instead of failing the update.
            var exported = System.Text.Json.Nodes.JsonNode.Parse(await Pulumi(dir, env, "stack", "export"))!;
            var resources = exported["deployment"]!["resources"]!.AsArray();
            var appUrn = resources.Single(r => r!["urn"]!.GetValue<string>().EndsWith("::apiApp"))!["urn"]!.GetValue<string>();
            resources.Remove(resources.Single(r => r!["urn"]!.GetValue<string>() == appUrn));
            foreach (var r in resources)
            {
                // Forget the app wherever the others recorded a dependency on it, so the edited state stays consistent.
                if (r!["dependencies"] is System.Text.Json.Nodes.JsonArray deps)
                    foreach (var d in deps.Where(d => d!.GetValue<string>() == appUrn).ToList()) deps.Remove(d);
                if (r["propertyDependencies"] is System.Text.Json.Nodes.JsonObject pd)
                    foreach (var (_, v) in pd)
                        if (v is System.Text.Json.Nodes.JsonArray a)
                            foreach (var d in a.Where(d => d!.GetValue<string>() == appUrn).ToList()) a.Remove(d);
            }
            var statePath = Path.Combine(dir, "state.json");
            await File.WriteAllTextAsync(statePath, exported.ToJsonString());
            await Pulumi(dir, env, "stack", "import", "--file", statePath);
            var backendUrl = await Pulumi(dir, env, "stack", "output", "backendUrl");
            urns = await Redeploy();
            Assert.DoesNotContain("::apiApp", urns);
            foreach (var name in new[] { "storage", "backend", "policy" })
                Assert.Contains($"::{name}", urns);
            Assert.Equal(backendUrl, await Pulumi(dir, env, "stack", "output", "backendUrl"));
            await File.WriteAllTextAsync(program, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");
            Assert.Contains("::backend", await Pulumi(dir, env, "stack", "--show-urns"));
        }
        finally
        {
            Directory.Delete(dir, true);
            Directory.Delete(backend, true);
        }
    }

    [Fact]
    public void State_resources_are_read_as_type_and_name_from_a_stack_export()
    {
        const string Export = """{"version":3,"deployment":{"resources":[{"urn":"urn:pulumi:dev::p::pulumi:pulumi:Stack::p-dev"},{"urn":"urn:pulumi:dev::p::azure-native:apimanagement:Backend::apimBackend"},{"urn":"urn:pulumi:dev::p::a:b:Parent$a:b:Child::c"}]}}""";
        Assert.Equal(["a:b:Child::c", "azure-native:apimanagement:Backend::apimBackend", "pulumi:pulumi:Stack::p-dev"], PulumiExtensions.ParseStateResources(Export).Order());
        Assert.Empty(PulumiExtensions.ParseStateResources(""));
        Assert.Empty(PulumiExtensions.ParseStateResources("""{"version":3,"deployment":{}}"""));
        Assert.Empty(PulumiExtensions.ParseStateResources("""{"version":3,"deployment":{"resources":null}}"""));
    }

    private static PulumiProgram TwoApps()
    {
        var p = new PulumiProgram();
        p.Resources["infra"] = Res("t:x:Infra", []);
        p.AddAppResource("appA", Res("t:x:App", []));
        p.AddAppResource("appB", Res("t:x:App", []));
        p.AddInfraResource("backendA", "t:x:Backend", Res("t:x:Backend", new() { ["url"] = "${appA.fqdn}" }));
        p.AddInfraResource("backendB", "t:x:Backend", Res("t:x:Backend", new() { ["url"] = "${appB.fqdn}" }));
        return p;
    }

    [Fact]
    public void Plan_keeps_the_full_program_and_targets_app_dependent_resources_when_every_app_is_in_state()
    {
        var plan = TwoApps().PlanProvision("p", "d", new HashSet<string> { "t:x:Infra::infra", "t:x:App::appA", "t:x:App::appB", "t:x:Backend::backendA", "t:x:Backend::backendB" });
        Assert.Null(plan.ProvisionYaml);
        Assert.Equal(["backendA", "backendB"], plan.ExtraTargets.Select(t => t.Name).Order());
    }

    [Fact]
    public void Plan_keeps_a_resource_in_state_that_depends_on_a_missing_app_as_it_is()
    {
        var plan = TwoApps().PlanProvision("p", "d", new HashSet<string> { "t:x:Infra::infra", "t:x:App::appA", "t:x:Backend::backendA", "t:x:Backend::backendB" });
        var yaml = plan.ProvisionYaml!;
        Assert.DoesNotContain("appB.fqdn", yaml);
        Assert.Contains("appA.fqdn", yaml);
        Assert.Contains("backendB", yaml);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(yaml, "ignoreChanges"));
        Assert.Equal(["backendA", "backendB"], plan.ExtraTargets.Select(t => t.Name).Order());
    }

    /// <summary>azure-native writes the API version it used into a resource's inputs, and refuses it in a program.</summary>
    [Fact]
    public void A_kept_resource_is_not_written_with_the_provider_s_own_inputs()
    {
        var old = new Dictionary<string, System.Text.Json.Nodes.JsonObject>
        {
            ["t:x:Backend::backendB"] = new() { ["url"] = "old", ["azureApiVersion"] = "2023-01-31" },
        };
        var plan = TwoApps().PlanProvision("p", "d",
            new HashSet<string> { "t:x:Infra::infra", "t:x:App::appA", "t:x:Backend::backendA", "t:x:Backend::backendB" }, [], old);

        Assert.Contains("\"old\"", plan.ProvisionYaml);
        Assert.DoesNotContain("azureApiVersion", plan.ProvisionYaml);
    }

    [Fact]
    public void Plan_does_not_target_omitted_resources_that_are_not_in_state_and_matches_on_type()
    {
        // First deploy: nothing in state, so nothing is targeted and every app-dependent resource is left out.
        var first = TwoApps().PlanProvision("p", "d", new HashSet<string>());
        Assert.Empty(first.ExtraTargets);
        Assert.DoesNotContain("backend", first.ProvisionYaml);

        // An app of the same name but another type counts as missing.
        var retyped = TwoApps().PlanProvision("p", "d", new HashSet<string> { "t:x:Other::appA", "t:x:App::appB", "t:x:Backend::backendA", "t:x:Backend::backendB" });
        Assert.DoesNotContain("appA.fqdn", retyped.ProvisionYaml);
        Assert.Contains("appB.fqdn", retyped.ProvisionYaml);
        Assert.Equal(["backendA", "backendB"], retyped.ExtraTargets.Select(t => t.Name).Order());
    }

    [Fact]
    public void Stale_urns_are_the_state_resources_the_program_no_longer_declares()
    {
        var p = new PulumiProgram();
        p.Resources["keep"] = Res("t:x:Keep");
        var json = """
        { "deployment": { "resources": [
          { "urn": "urn:pulumi:dev::proj::pulumi:pulumi:Stack::proj-dev" },
          { "urn": "urn:pulumi:dev::proj::pulumi:providers:azure-native::default_1" },
          { "urn": "urn:pulumi:dev::proj::t:x:Keep::keep" },
          { "urn": "urn:pulumi:dev::proj::t:x:Op::removedOp" },
          { "urn": "urn:pulumi:dev::proj::t:x:Keep::renamed" },
          { "urn": "urn:pulumi:dev::proj::t:x:Keep$t:x:Child::liveChild", "parent": "urn:pulumi:dev::proj::t:x:Keep::keep" },
          { "urn": "urn:pulumi:dev::proj::t:x:Gone::gone" },
          { "urn": "urn:pulumi:dev::proj::t:x:Gone$t:x:Child::goneChild", "parent": "urn:pulumi:dev::proj::t:x:Gone::gone" }
        ] } }
        """;
        Assert.Equal(
            ["urn:pulumi:dev::proj::t:x:Op::removedOp", "urn:pulumi:dev::proj::t:x:Keep::renamed", "urn:pulumi:dev::proj::t:x:Gone::gone", "urn:pulumi:dev::proj::t:x:Gone$t:x:Child::goneChild"],
            PulumiExtensions.ParseStaleUrns(json, p.DeclaresResource));
        Assert.Empty(PulumiExtensions.ParseStaleUrns("", p.DeclaresResource));
    }

    /// <summary>Issue #407: a targeted 'up' cannot change the version of a provider that an app in state still uses.</summary>
    [Fact]
    public void A_variable_that_reads_a_new_app_is_not_left_read_by_a_kept_app_during_a_version_move()
    {
        var p = new PulumiProgram();
        p.Variables["v"] = "${newApp.hex}";
        p.AddAppResource("mover", Res("t:x:App", []));
        p.AddAppResource("stay", Res("t:x:App", new() { ["url"] = "${v}" }));
        p.AddAppResource("newApp", Res("t:x:App", []));

        var plan = p.PlanProvision("p", "d", new HashSet<string> { "t:x:App::mover", "t:x:App::stay" },
            [("t:x:App", "mover", "urn:mover")]);

        Assert.DoesNotContain("${v}", plan.ProvisionYaml);
    }

    [Fact]
    public void A_deleted_resource_with_a_secret_is_left_to_the_deploy_pass()
    {
        var state = """
            {"deployment":{"resources":[
              {"urn":"urn:pulumi:dev::p::t:x:App::appA","inputs":{}},
              {"urn":"urn:pulumi:dev::p::t:x:Backend::backendB","pendingReplacement":true,
               "inputs":{"key":{"4dabf18193072939515e22adb298388d":"1b47","ciphertext":"x"}}},
              {"urn":"urn:pulumi:dev::p::t:x:Backend::backendA","delete":true,"inputs":{"url":"old"}}
            ]}}
            """;
        var lost = PulumiExtensions.ParseUnfinishedResources(state);
        Assert.Equal(["t:x:Backend::backendB"], lost);
        Assert.DoesNotContain("t:x:Backend::backendA", PulumiExtensions.ParseStateInputs(state).Keys);

        var plan = TwoApps().PlanProvision("p", "d", PulumiExtensions.ParseStateResources(state), [], unfinished: lost);

        Assert.DoesNotContain("backendB", plan.ProvisionYaml);
        Assert.Contains(plan.ExtraTargets, t => t.Name == "backendB");
    }

    [Fact]
    public void An_app_is_targeted_only_when_the_program_no_longer_allows_its_old_order_and_never_when_unfinished()
    {
        var p = new PulumiProgram();
        p.AddAppResource("appA", Res("t:x:App", new() { ["name"] = "a" }));
        p.Resources["infra"] = Res("t:x:Infra", new() { ["app"] = "${appA.fqdn}" }); // the other way round than before
        p.AddAppResource("appB", Res("t:x:App", new() { ["name"] = "b" }));
        p.Resources["other"] = Res("t:x:Infra");
        var state = new HashSet<string> { "t:x:App::appA", "t:x:App::appB", "t:x:Infra::infra", "t:x:Infra::other" };
        var old = new Dictionary<string, HashSet<string>>
        {
            ["t:x:App::appA"] = ["t:x:Infra::infra"],
            ["t:x:App::appB"] = ["t:x:Infra::other"],
        };

        var plan = p.PlanProvision("p", "d", state, [], oldDependencies: old);

        Assert.Contains(plan.ExtraTargets, t => t.Name == "appA");
        Assert.DoesNotContain(plan.ExtraTargets, t => t.Name == "appB"); // ordered after 'other' instead
        Assert.Contains("\"${other}\"", plan.ProvisionYaml);

        var unfinished = p.PlanProvision("p", "d", state, [], unfinished: new HashSet<string> { "t:x:App::appA" }, oldDependencies: old);
        Assert.DoesNotContain(unfinished.ExtraTargets, t => t.Name == "appA");
    }

    [Fact]
    public void Infrastructure_that_reads_a_new_app_and_loses_a_dependency_is_left_to_the_deploy_pass()
    {
        var state = new HashSet<string> { "t:x:Infra::infra", "t:x:App::appA", "t:x:Backend::backendA", "t:x:Backend::backendB" };
        var old = new Dictionary<string, HashSet<string>> { ["t:x:Backend::backendB"] = ["t:x:Backend::removed"] };

        var plan = TwoApps().PlanProvision("p", "d", state, [], oldDependencies: old); // appB is new

        Assert.DoesNotContain("backendB", plan.ProvisionYaml);
        Assert.Contains(plan.ExtraTargets, t => t.Name == "backendB"); // deleted now, before what it pointed at
    }

    [Fact]
    public void An_app_with_a_replaced_copy_still_to_be_deleted_is_targeted_with_its_changes_ignored()
    {
        var state = new HashSet<string> { "t:x:App::appA", "t:x:App::appB" };
        var p = new PulumiProgram();
        p.AddAppResource("appA", Res("t:x:App", new() { ["url"] = "${newApp.fqdn}" })); // kept, not deleted
        p.AddAppResource("appB", Res("t:x:App", []));
        p.AddAppResource("newApp", Res("t:x:App", []));

        var plan = p.PlanProvision("p", "d", state, [], undeleted: new HashSet<string> { "t:x:App::appA" });

        Assert.Equal(["appA"], plan.ExtraTargets.Select(t => t.Name));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(plan.ProvisionYaml!, "ignoreChanges"));
    }

    [Fact]
    public void What_an_unfinished_app_depended_on_is_kept_without_reading_it()
    {
        var p = new PulumiProgram();
        p.AddAppResource("appA", Res("t:x:App", []));
        p.AddInfraResource("infra", "t:x:Infra", Res("t:x:Infra", new() { ["app"] = "${appA.fqdn}" }));
        var state = new HashSet<string> { "t:x:App::appA", "t:x:Infra::infra" };
        var old = new Dictionary<string, HashSet<string>> { ["t:x:App::appA"] = ["t:x:Infra::infra"] };

        var plan = p.PlanProvision("p", "d", state, [], unfinished: new HashSet<string> { "t:x:App::appA" }, oldDependencies: old);

        Assert.DoesNotContain("${appA", plan.ProvisionYaml);
        Assert.Contains("\"${infra}\"", plan.ProvisionYaml); // appA comes after it, as before
        Assert.Equal(["infra"], plan.ExtraTargets.Select(t => t.Name));
    }

    [Fact]
    public void What_an_unfinished_app_depended_on_is_kept_without_reading_another_that_comes_after_it()
    {
        var p = new PulumiProgram();
        p.AddAppResource("appA", Res("t:x:App", []));
        p.AddAppResource("appB", Res("t:x:App", []));
        p.AddInfraResource("infra", "t:x:Infra", Res("t:x:Infra", new() { ["app"] = "${appB.fqdn}" }));
        var state = new HashSet<string> { "t:x:App::appA", "t:x:App::appB", "t:x:Infra::infra" };
        // Neither app is targeted, so the order stays infra, appA, appB.
        var old = new Dictionary<string, HashSet<string>>
        {
            ["t:x:App::appA"] = ["t:x:Infra::infra"],
            ["t:x:App::appB"] = ["t:x:App::appA"],
        };

        var plan = p.PlanProvision("p", "d", state, [], unfinished: new HashSet<string> { "t:x:App::appA", "t:x:App::appB" }, oldDependencies: old);

        Assert.DoesNotContain("${appB", plan.ProvisionYaml);
        Assert.Contains("\"${infra}\"", plan.ProvisionYaml);
        Assert.Contains("\"${appA}\"", plan.ProvisionYaml);
        Assert.Equal(["infra"], plan.ExtraTargets.Select(t => t.Name));
    }

    [Fact]
    public void An_unfinished_app_is_ordered_after_what_a_left_out_dependency_that_it_no_longer_reads_depended_on()
    {
        var p = new PulumiProgram();
        p.AddAppResource("newApp", Res("t:x:App", []));
        p.AddAppResource("api", Res("t:x:App", []));
        p.AddAppResource("web", Res("t:x:App", []));
        p.AddInfraResource("backend", "t:x:Backend", Res("t:x:Backend", new() { ["url"] = "${newApp.fqdn}" }));
        var state = new HashSet<string> { "t:x:App::api", "t:x:App::web", "t:x:Backend::backend" };
        var old = new Dictionary<string, HashSet<string>> { ["t:x:App::web"] = ["t:x:Backend::backend"], ["t:x:Backend::backend"] = ["t:x:App::api"] };

        // The backend is left out because its creation failed and it reads the new app.
        var plan = p.PlanProvision("p", "d", state, [], unfinished: new HashSet<string> { "t:x:App::web", "t:x:Backend::backend" }, oldDependencies: old);

        Assert.Contains("\"${api}\"", plan.ProvisionYaml);
        Assert.Equal(["backend"], plan.ExtraTargets.Select(t => t.Name));
    }

    [Fact]
    public void A_removed_workload_that_depended_on_an_unfinished_app_is_not_targeted()
    {
        var p = new PulumiProgram();
        p.AddAppResource("appA", Res("t:x:App", []));
        p.AddInfraResource("infra", "t:x:Infra", Res("t:x:Infra", new() { ["app"] = "${appA.fqdn}" }));
        var state = new HashSet<string> { "t:x:App::appA", "t:x:Infra::infra", "t:x:App::gone" };
        var old = new Dictionary<string, HashSet<string>> { ["t:x:App::appA"] = ["t:x:Infra::infra"], ["t:x:App::gone"] = ["t:x:App::appA"] };
        var gone = new Dictionary<string, object?>
        {
            ["type"] = "t:x:App",
            ["properties"] = new Dictionary<string, object?>(),
            ["options"] = new Dictionary<string, object?> { ["dependsOn"] = new List<object?> { "${appA}" } },
        };

        var plan = p.PlanProvision("p", "d", state, [], unfinished: new HashSet<string> { "t:x:App::appA" }, oldDependencies: old,
            removed: new Dictionary<string, object?> { ["gone"] = gone });

        Assert.Equal(["infra"], plan.ExtraTargets.Select(t => t.Name));
        Assert.Contains("\"${appA}\"", plan.ProvisionYaml); // still after it
        Assert.DoesNotContain("${appA.", plan.ProvisionYaml);
    }

    [Fact]
    public void An_app_is_ordered_after_what_a_removed_dependency_depended_on()
    {
        var p = new PulumiProgram();
        p.Resources["environment"] = Res("t:x:Environment");
        p.AddAppResource("web", Res("t:x:App", []));
        var state = new HashSet<string> { "t:x:Environment::environment", "t:x:App::api", "t:x:App::web" };
        var old = new Dictionary<string, HashSet<string>>
        {
            ["t:x:App::web"] = ["t:x:App::api"],
            ["t:x:App::api"] = ["t:x:Environment::environment"],
        };

        var plan = p.PlanProvision("p", "d", state, [], oldDependencies: old);

        Assert.Contains("\"${environment}\"", plan.ProvisionYaml);
        Assert.Empty(plan.ExtraTargets);
    }

    [Fact]
    public void An_app_is_ordered_after_what_a_left_out_dependency_depended_on()
    {
        var p = new PulumiProgram();
        p.Resources["environment"] = Res("t:x:Environment");
        p.AddAppResource("web", Res("t:x:App", new() { ["url"] = "${backend.url}" }));
        p.AddAppResource("newApp", Res("t:x:App", []));
        p.AddInfraResource("backend", "t:x:Backend", Res("t:x:Backend", new() { ["url"] = "${newApp.fqdn}" }));
        var state = new HashSet<string> { "t:x:Environment::environment", "t:x:App::web", "t:x:Backend::backend" };
        var old = new Dictionary<string, HashSet<string>>
        {
            ["t:x:App::web"] = ["t:x:Backend::backend"],
            ["t:x:Backend::backend"] = ["t:x:Environment::environment", "t:x:Backend::removed"], // lost: left out
        };

        var plan = p.PlanProvision("p", "d", state, [], oldDependencies: old);

        Assert.Contains("\"${environment}\"", plan.ProvisionYaml);
        Assert.DoesNotContain(plan.ExtraTargets, t => t.Name == "web");
    }

    /// <summary>
    /// Issue #447, against the real pulumi CLI. The state of a failed replacement or rollout is made by editing an export.
    /// </summary>
    [PulumiCliTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_redeploy_after_a_failed_deploy_passes_the_provision_pass(bool oldCopy)
    {
        const string Random = "random:index/randomId:RandomId";
        static Dictionary<string, object?> Reads(params string[] names) =>
            new() { ["byteLength"] = 4, ["keepers"] = new Dictionary<string, object?> { ["s"] = string.Concat(names.Select(n => "${" + n + ".hex}")) } };

        var p = new PulumiProgram();
        p.Resources["other"] = Res(Random, new() { ["byteLength"] = 4 });
        p.Resources["storage"] = Res(Random, new() { ["byteLength"] = 4 });
        p.AddAppResource("apiApp", Res(Random, Reads("storage")));

        var dir = Directory.CreateTempSubdirectory("pulumi-split-").FullName;
        var backend = Directory.CreateTempSubdirectory("pulumi-state-").FullName;
        try
        {
            var env = new Dictionary<string, string>
            {
                ["PULUMI_BACKEND_URL"] = "file://" + backend,
                ["PULUMI_CONFIG_PASSPHRASE"] = "x",
                ["PULUMI_SKIP_UPDATE_CHECK"] = "true",
            };
            var programFile = Path.Combine(dir, "Pulumi.yaml");
            await File.WriteAllTextAsync(programFile, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "stack", "init", "dev");
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");

            var export = JsonNode.Parse(await Pulumi(dir, env, "stack", "export"))!;
            var resources = export["deployment"]!["resources"]!.AsArray();
            var app = resources.Single(r => r!["urn"]!.GetValue<string>().EndsWith("::apiApp"))!;
            if (oldCopy)
            {
                var copy = app.DeepClone();
                copy["delete"] = true;
                resources.Add(copy);
            }
            else app["initErrors"] = new JsonArray("rollout failed");
            var file = Path.Combine(dir, "state.json");
            await File.WriteAllTextAsync(file, export.ToJsonString());
            await Pulumi(dir, env, "stack", "import", "--file", file);

            // Storage now reads a new app; with a failed rollout, the app that read storage too, and no longer the other way round.
            p.AddAppResource("newApp", Res(Random, new() { ["byteLength"] = 4 }));
            ((Dictionary<string, object?>)p.Resources["storage"]!)["properties"] = oldCopy ? Reads("newApp") : Reads("apiApp", "newApp");
            if (!oldCopy) ((Dictionary<string, object?>)p.Resources["apiApp"]!)["properties"] = new Dictionary<string, object?> { ["byteLength"] = 4 };

            var state = await Pulumi(dir, env, "stack", "export");
            var plan = p.PlanProvision("split", "test", PulumiExtensions.ParseStateResources(state), [],
                PulumiExtensions.ParseStateInputs(state), PulumiExtensions.ParseUnfinishedResources(state),
                PulumiExtensions.ParseStateDependencies(state), PulumiExtensions.ParseUndeletedResources(state));
            var targets = p.GetInfrastructureTargets().Concat(plan.ExtraTargets)
                .Select(t => $"urn:pulumi:dev::split::{t.Type}::{t.Name}").Distinct();
            await File.WriteAllTextAsync(programFile, plan.ProvisionYaml ?? p.ToYaml("split", "test"));
            await Pulumi(dir, env, ["up", "--yes", "--skip-preview", "--non-interactive", .. targets.SelectMany(t => new[] { "--target", t })]);

            await File.WriteAllTextAsync(programFile, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");
        }
        finally
        {
            Directory.Delete(dir, true);
            Directory.Delete(backend, true);
        }
    }

    [Fact]
    public void State_urns_and_unfinished_resources_are_read_from_the_export()
    {
        const string State = """
            {"deployment":{"resources":[
              {"urn":"urn:pulumi:dev::p::t:x:Group$t:x:App::web","initErrors":["timed out"]},
              {"urn":"urn:pulumi:dev::p::t:x:App::api","pendingReplacement":true},
              {"urn":"urn:pulumi:dev::p::t:x:App::fine"}
            ]}}
            """;

        Assert.Equal(["t:x:App::api", "t:x:App::web"], PulumiExtensions.ParseUnfinishedResources(State).Order());
        Assert.Equal("urn:pulumi:dev::p::t:x:Group$t:x:App::web", PulumiExtensions.ParseStateUrns(State)["t:x:App::web"]);
    }

    [PulumiCliFact]
    public async Task A_redeploy_can_drop_an_apps_dependency_on_a_resource()
    {
        const string Random = "random:index/randomId:RandomId";
        // The app is declared first, so nothing but the provision plan orders it after the storage it no longer reads.
        static PulumiProgram Program(string value)
        {
            var p = new PulumiProgram();
            p.AddAppResource("apiApp", Res(Random, new() { ["byteLength"] = 4, ["keepers"] = new Dictionary<string, object?> { ["s"] = value } }));
            p.Resources["storage"] = Res(Random, new() { ["byteLength"] = 4 });
            return p;
        }

        var dir = Directory.CreateTempSubdirectory("pulumi-split-").FullName;
        var backend = Directory.CreateTempSubdirectory("pulumi-state-").FullName;
        try
        {
            var env = new Dictionary<string, string>
            {
                ["PULUMI_BACKEND_URL"] = "file://" + backend,
                ["PULUMI_CONFIG_PASSPHRASE"] = "x",
                ["PULUMI_SKIP_UPDATE_CHECK"] = "true",
            };
            var file = Path.Combine(dir, "Pulumi.yaml");
            await File.WriteAllTextAsync(file, Program("${storage.hex}").ToYaml("split", "test"));
            await Pulumi(dir, env, "stack", "init", "dev");
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");

            var p = Program("literal");
            var state = await Pulumi(dir, env, "stack", "export");
            var plan = p.PlanProvision("split", "test", PulumiExtensions.ParseStateResources(state), [],
                oldDependencies: PulumiExtensions.ParseStateDependencies(state));
            var provision = new List<string> { "up", "--yes", "--skip-preview", "--non-interactive" };
            foreach (var (type, name) in p.GetInfrastructureTargets().Concat(plan.ExtraTargets))
                provision.AddRange(["--target", $"urn:pulumi:dev::split::{type}::{name}"]);
            await File.WriteAllTextAsync(file, plan.ProvisionYaml!);
            await Pulumi(dir, env, provision.ToArray());
            await File.WriteAllTextAsync(file, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");
        }
        finally
        {
            Directory.Delete(dir, true);
            Directory.Delete(backend, true);
        }
    }

    [PulumiCliFact]
    public async Task A_redeploy_can_change_the_provider_version_of_a_stack_with_apps()
    {
        var p = new PulumiProgram();
        p.Resources["storage"] = Res("random:index/randomId:RandomId", new() { ["byteLength"] = 4 });
        p.AddAppResource("apiApp", Res("random:index/randomId:RandomId", new() { ["byteLength"] = 4, ["keepers"] = new Dictionary<string, object?> { ["s"] = "${storage.hex}" } }));
        p.Outputs["apiFqdn"] = "${apiApp.hex}";

        var dir = Directory.CreateTempSubdirectory("pulumi-split-").FullName;
        var backend = Directory.CreateTempSubdirectory("pulumi-state-").FullName;
        try
        {
            var env = new Dictionary<string, string>
            {
                ["PULUMI_BACKEND_URL"] = "file://" + backend,
                ["PULUMI_CONFIG_PASSPHRASE"] = "x",
                ["PULUMI_SKIP_UPDATE_CHECK"] = "true",
            };
            var programFile = Path.Combine(dir, "Pulumi.yaml");
            // Deployed without a version, as before the versions were pinned.
            await File.WriteAllTextAsync(programFile, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "stack", "init", "dev");
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");
            var app = await Pulumi(dir, env, "stack", "output", "apiFqdn");

            p.ProviderVersions["random"] = "4.16.0";
            var targets = p.GetInfrastructureTargets().Select(t => $"urn:pulumi:dev::split::{t.Type}::{t.Name}").ToHashSet();
            var state = await Pulumi(dir, env, "stack", "export");
            var moving = PulumiProviderVersions.OnOtherProviders(state, p.ProviderVersions, targets);
            var plan = p.PlanProvision("split", "test", PulumiExtensions.ParseStateResources(state), moving);
            targets.UnionWith(moving.Select(m => m.Urn));
            foreach (var (type, name) in plan.ExtraTargets) targets.Add($"urn:pulumi:dev::split::{type}::{name}");
            await File.WriteAllTextAsync(programFile, plan.ProvisionYaml ?? p.ToYaml("split", "test"));
            await Pulumi(dir, env, ["up", "--yes", "--skip-preview", "--non-interactive", .. targets.SelectMany(t => new[] { "--target", t })]);

            await File.WriteAllTextAsync(programFile, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");

            Assert.Equal(app, await Pulumi(dir, env, "stack", "output", "apiFqdn"));
            Assert.Contains("pulumi:providers:random::default_4_16_0", await Pulumi(dir, env, "stack", "export"));

            // As after a deploy that failed halfway: one app has moved to the next version and one has not.
            p.AddAppResource("webApp", Res("random:index/randomId:RandomId", new() { ["byteLength"] = 4 }));
            await File.WriteAllTextAsync(programFile, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");
            p.ProviderVersions["random"] = "4.21.6";
            // apiApp fails, after webApp has moved.
            var api = (Dictionary<string, object?>)p.Resources["apiApp"]!;
            var properties = api["properties"];
            api["properties"] = new Dictionary<string, object?> { ["byteLength"] = -1 };
            api["options"] = new Dictionary<string, object?> { ["dependsOn"] = new List<object?> { "${webApp}" } };
            await File.WriteAllTextAsync(programFile, p.ToYaml("split", "test"));
            await Assert.ThrowsAnyAsync<Exception>(() => Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive"));
            api["properties"] = properties;
            var mixed = await Pulumi(dir, env, "stack", "export");
            Assert.Contains("default_4_16_0::", mixed);
            Assert.Contains("default_4_21_6::", mixed);

            // An app that is not in the state yet, which an app that moves already reads: a targeted update can't create it.
            p.AddAppResource("newApp", Res("random:index/randomId:RandomId", new() { ["byteLength"] = 4 }));
            api["options"] = new Dictionary<string, object?> { ["dependsOn"] = new List<object?> { "${webApp}", "${newApp}" } };
            api["properties"] = new Dictionary<string, object?>
            {
                ["byteLength"] = "${newApp.byteLength}",
                ["prefix"] = new Dictionary<string, object?>
                {
                    ["fn::select"] = new List<object?> { 0, new Dictionary<string, object?> { ["fn::split"] = new List<object?> { "-", "${newApp.hex}" } } }
                }
            };

            targets = p.GetInfrastructureTargets().Select(t => $"urn:pulumi:dev::split::{t.Type}::{t.Name}").ToHashSet();
            state = await Pulumi(dir, env, "stack", "export");
            moving = PulumiProviderVersions.OnOtherProviders(state, p.ProviderVersions, targets);
            Assert.Contains(moving, m => m.Name == "apiApp");
            plan = p.PlanProvision("split", "test", PulumiExtensions.ParseStateResources(state), moving);
            targets.UnionWith(moving.Select(m => m.Urn));
            foreach (var (type, name) in plan.ExtraTargets) targets.Add($"urn:pulumi:dev::split::{type}::{name}");
            await File.WriteAllTextAsync(programFile, plan.ProvisionYaml ?? p.ToYaml("split", "test"));
            await Pulumi(dir, env, ["up", "--yes", "--skip-preview", "--non-interactive", .. targets.SelectMany(t => new[] { "--target", t })]);
            await File.WriteAllTextAsync(programFile, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");
            Assert.DoesNotContain("default_4_16_0::", await Pulumi(dir, env, "stack", "export"));
        }
        finally
        {
            Directory.Delete(dir, true);
            Directory.Delete(backend, true);
        }
    }

    /// <summary>Issue #425: a redeploy must not delete a running app that now reads a new app.</summary>
    [PulumiCliFact]
    public async Task A_redeploy_keeps_the_resources_that_now_read_a_new_app()
    {
        const string Random = "random:index/randomId:RandomId";
        static Dictionary<string, object?> Reads(string name) =>
            new() { ["byteLength"] = 4, ["keepers"] = new Dictionary<string, object?> { ["s"] = "${" + name + ".hex}" } };

        var p = new PulumiProgram();
        p.Resources["storage"] = Res(Random, new() { ["byteLength"] = 4 });
        p.AddAppResource("apiApp", Res(Random, new() { ["byteLength"] = 4 }));
        p.AddInfraResource("backend", Random, Res(Random, Reads("apiApp")));
        p.AddAppResource("webApp", Res(Random, Reads("backend")));
        // Like an API policy: its only dependency is the backend.
        p.Resources["policy"] = Res(Random, new() { ["byteLength"] = 4 }, new() { ["dependsOn"] = new List<object?> { "${backend}" } });
        p.Outputs["web"] = "${webApp.hex}";
        p.Outputs["backend"] = "${backend.hex}";

        var dir = Directory.CreateTempSubdirectory("pulumi-split-").FullName;
        var backend = Directory.CreateTempSubdirectory("pulumi-state-").FullName;
        try
        {
            var env = new Dictionary<string, string>
            {
                ["PULUMI_BACKEND_URL"] = "file://" + backend,
                ["PULUMI_CONFIG_PASSPHRASE"] = "x",
                ["PULUMI_SKIP_UPDATE_CHECK"] = "true",
            };
            var programFile = Path.Combine(dir, "Pulumi.yaml");
            await File.WriteAllTextAsync(programFile, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "stack", "init", "dev");
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");
            var web = await Pulumi(dir, env, "stack", "output", "web");
            var was = await Pulumi(dir, env, "stack", "output", "backend");

            // The backend now reads a new app, and the running app reads that app too.
            p.AddAppResource("newApp", Res(Random, new() { ["byteLength"] = 4 }));
            p.AddInfraResource("newBackend", Random, Res(Random, Reads("newApp")));
            ((Dictionary<string, object?>)p.Resources["policy"]!)["options"] = new Dictionary<string, object?>
            {
                ["dependsOn"] = new List<object?> { "${newBackend}" }, ["deletedWith"] = "${newApp}",
            };
            ((Dictionary<string, object?>)p.Resources["backend"]!)["properties"] = Reads("newApp");
            ((Dictionary<string, object?>)p.Resources["webApp"]!)["properties"] = new Dictionary<string, object?>
            {
                ["byteLength"] = 4,
                // One value reads both, so nothing is left that refers to the backend.
                ["keepers"] = new Dictionary<string, object?> { ["s"] = "${backend.hex}-${newApp.hex}" },
            };

            var state = await Pulumi(dir, env, "stack", "export");
            var plan = p.PlanProvision("split", "test", PulumiExtensions.ParseStateResources(state));
            var targets = p.GetInfrastructureTargets().Concat(plan.ExtraTargets)
                .Select(t => $"urn:pulumi:dev::split::{t.Type}::{t.Name}").Distinct();
            await File.WriteAllTextAsync(programFile, plan.ProvisionYaml ?? p.ToYaml("split", "test"));
            await Pulumi(dir, env, ["up", "--yes", "--skip-preview", "--non-interactive", .. targets.SelectMany(t => new[] { "--target", t })]);

            Assert.Equal(web, await Pulumi(dir, env, "stack", "output", "web"));
            Assert.Equal(was, await Pulumi(dir, env, "stack", "output", "backend"));

            // The deploy pass applies the change.
            await File.WriteAllTextAsync(programFile, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");
            Assert.NotEqual(web, await Pulumi(dir, env, "stack", "output", "web"));
        }
        finally
        {
            Directory.Delete(dir, true);
            Directory.Delete(backend, true);
        }
    }

    /// <summary>
    /// A kept resource that is deleted with what it depends on, and recreated in the provision pass, is created from the
    /// values in the state, not from nothing.
    /// </summary>
    [PulumiCliFact]
    public async Task A_kept_resource_that_has_to_be_recreated_gets_the_values_it_had()
    {
        const string Random = "random:index/randomId:RandomId";
        var p = new PulumiProgram();
        p.AddAppResource("apiApp", Res(Random, new() { ["byteLength"] = 4 }));
        Dictionary<string, object?> Storage(string keeper) => Res(Random,
            new() { ["byteLength"] = 4, ["keepers"] = new Dictionary<string, object?> { ["k"] = keeper } },
            new() { ["deleteBeforeReplace"] = true });
        p.Resources["storage"] = Storage("one");
        p.AddInfraResource("backend", Random, Res(Random, new()
        {
            ["byteLength"] = "${apiApp.byteLength}", ["prefix"] = "a$${b}-",
            ["keepers"] = new Dictionary<string, object?> { ["s"] = "${storage.hex}" },
        }));
        p.Outputs["backend"] = "${backend.hex}";

        var dir = Directory.CreateTempSubdirectory("pulumi-split-").FullName;
        var backend = Directory.CreateTempSubdirectory("pulumi-state-").FullName;
        try
        {
            var env = new Dictionary<string, string>
            {
                ["PULUMI_BACKEND_URL"] = "file://" + backend,
                ["PULUMI_CONFIG_PASSPHRASE"] = "x",
                ["PULUMI_SKIP_UPDATE_CHECK"] = "true",
            };
            var programFile = Path.Combine(dir, "Pulumi.yaml");
            await File.WriteAllTextAsync(programFile, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "stack", "init", "dev");
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");

            ((Dictionary<string, object?>)p.Resources["storage"]!)["properties"] =
                ((Dictionary<string, object?>)Storage("two")!)["properties"];
            p.AddAppResource("newApp", Res(Random, new() { ["byteLength"] = 4 }));
            var properties = (Dictionary<string, object?>)((Dictionary<string, object?>)p.Resources["backend"]!)["properties"]!;
            properties["byteLength"] = "${newApp.byteLength}";
            properties["prefix"] = "${newApp.hex}-";

            var state = await Pulumi(dir, env, "stack", "export");
            var plan = p.PlanProvision("split", "test", PulumiExtensions.ParseStateResources(state), [],
                PulumiExtensions.ParseStateInputs(state));
            var targets = p.GetInfrastructureTargets().Concat(plan.ExtraTargets)
                .Select(t => $"urn:pulumi:dev::split::{t.Type}::{t.Name}").Distinct();
            await File.WriteAllTextAsync(programFile, plan.ProvisionYaml!);
            await Pulumi(dir, env, ["up", "--yes", "--skip-preview", "--non-interactive", .. targets.SelectMany(t => new[] { "--target", t })]);
            Assert.StartsWith("a${b}-", (await Pulumi(dir, env, "stack", "output", "backend")).Trim());

            await File.WriteAllTextAsync(programFile, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");
        }
        finally
        {
            Directory.Delete(dir, true);
            Directory.Delete(backend, true);
        }
    }

    /// <summary>Issue #236: a resource removed from the model between two deploys must be targeted by the provision pass, or Pulumi refuses to delete it.</summary>
    [PulumiCliFact]
    public async Task Provision_pass_deletes_a_resource_removed_from_the_model()
    {
        var p = new PulumiProgram();
        p.Resources["storage"] = Res("random:index/randomId:RandomId", new() { ["byteLength"] = 4 });
        // Like an APIM operation under its API: it references a targeted resource, so Pulumi insists on targeting its deletion.
        p.Resources["operation"] = Res("random:index/randomId:RandomId", new() { ["byteLength"] = 4, ["keepers"] = new Dictionary<string, object?> { ["s"] = "${storage.hex}" } });
        p.AddAppResource("apiApp", Res("random:index/randomId:RandomId", new() { ["byteLength"] = 4 }));

        var dir = Directory.CreateTempSubdirectory("pulumi-split-").FullName;
        var backend = Directory.CreateTempSubdirectory("pulumi-state-").FullName;
        try
        {
            var env = new Dictionary<string, string>
            {
                ["PULUMI_BACKEND_URL"] = "file://" + backend,
                ["PULUMI_CONFIG_PASSPHRASE"] = "x",
                ["PULUMI_SKIP_UPDATE_CHECK"] = "true",
            };
            await File.WriteAllTextAsync(Path.Combine(dir, "Pulumi.yaml"), p.ToYaml("split", "test"));
            await Pulumi(dir, env, "stack", "init", "dev");
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");

            // The next model no longer has the operation.
            p.Resources.Remove("operation");
            await File.WriteAllTextAsync(Path.Combine(dir, "Pulumi.yaml"), p.ToYaml("split", "test"));

            var args = new List<string> { "up", "--yes", "--skip-preview", "--non-interactive" };
            foreach (var (type, name) in p.GetInfrastructureTargets())
                args.AddRange(["--target", $"urn:pulumi:dev::split::{type}::{name}"]);

            var refusal = await Assert.ThrowsAnyAsync<Exception>(() => Pulumi(dir, env, args.ToArray()));
            Assert.Contains("will be destroyed but was not specified in --target list", refusal.Message);

            foreach (var urn in PulumiExtensions.ParseStaleUrns(await Pulumi(dir, env, "stack", "export"), p.DeclaresResource))
                args.AddRange(["--target", urn]);
            await Pulumi(dir, env, args.ToArray());

            var urns = await Pulumi(dir, env, "stack", "--show-urns");
            Assert.Contains("::storage", urns);
            Assert.Contains("::apiApp", urns);
            Assert.DoesNotContain("::operation", urns);
        }
        finally
        {
            Directory.Delete(dir, true);
            Directory.Delete(backend, true);
        }
    }

    /// <summary>Issue #554: a removed app is deleted by the deploy pass, after what read it is updated, not by the provision pass.</summary>
    [PulumiCliFact]
    public async Task Provision_pass_leaves_a_removed_app_for_the_deploy_pass()
    {
        const string Random = "random:index/randomId:RandomId";
        const string App = "kubernetes:core/v1:Service"; // a workload type, stood in for below
        var p = new PulumiProgram();
        p.Resources["storage"] = Res(Random, new() { ["byteLength"] = 4 });
        p.AddAppResource("reader", Res(Random, new() { ["byteLength"] = 4 }));

        var dir = Directory.CreateTempSubdirectory("pulumi-split-").FullName;
        var backend = Directory.CreateTempSubdirectory("pulumi-state-").FullName;
        try
        {
            var env = new Dictionary<string, string>
            {
                ["PULUMI_BACKEND_URL"] = "file://" + backend,
                ["PULUMI_CONFIG_PASSPHRASE"] = "x",
                ["PULUMI_SKIP_UPDATE_CHECK"] = "true",
            };
            var programFile = Path.Combine(dir, "Pulumi.yaml");
            var before = new PulumiProgram();
            before.Resources["storage"] = p.Resources["storage"];
            before.AddAppResource("reader", Res(Random, new() { ["byteLength"] = 4 }));
            before.AddAppResource("extra", new Dictionary<string, object?>
            {
                ["type"] = Random,
                ["properties"] = new Dictionary<string, object?> { ["byteLength"] = 4, ["keepers"] = new Dictionary<string, object?> { ["s"] = "${storage.hex}" } },
            });
            await File.WriteAllTextAsync(programFile, before.ToYaml("split", "test"));
            await Pulumi(dir, env, "stack", "init", "dev");
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");

            // The CLI has no local provider with a workload type, so the export is read as if 'extra' were one.
            var state = (await Pulumi(dir, env, "stack", "export")).Replace($"{Random}::extra", $"{App}::extra")
                // The random provider would be read as that type's.
                .Replace("\"provider\":", "\"randomProvider\":");
            var removed = p.RemovedWorkloads(state);
            var definition = Assert.IsType<Dictionary<string, object?>>(removed["extra"]);
            definition["type"] = Random;

            var plan = p.PlanProvision("split", "test", PulumiExtensions.ParseStateResources(state), [], removed: removed);
            Assert.False(p.DeclaresResource($"{Random}::extra"));
            await File.WriteAllTextAsync(programFile, plan.ProvisionYaml!);
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive", "--target", $"urn:pulumi:dev::split::{Random}::storage");
            Assert.Contains("::extra", await Pulumi(dir, env, "stack", "--show-urns"));

            await File.WriteAllTextAsync(programFile, p.ToYaml("split", "test"));
            await Pulumi(dir, env, "up", "--yes", "--skip-preview", "--non-interactive");
            Assert.DoesNotContain("::extra", await Pulumi(dir, env, "stack", "--show-urns"));
        }
        finally
        {
            Directory.Delete(dir, true);
            Directory.Delete(backend, true);
        }
    }

    [Fact]
    public void Removed_workloads_keep_their_order_and_leave_out_what_cannot_be_kept()
    {
        static string Resource(string type, string name, string extra = "", string inputs = "{}") =>
            $$"""{"urn":"urn:pulumi:dev::p::{{type}}::{{name}}","inputs":{{inputs}}{{extra}}}""";
        const string Deployment = "kubernetes:apps/v1:Deployment";
        const string Config = "kubernetes:core/v1:ConfigMap";
        const string App = "azure-native:app:ContainerApp";
        static string DependsOn(string type, string name) => $$""","dependencies":["urn:pulumi:dev::p::{{type}}::{{name}}"]""";
        var p = new PulumiProgram();
        p.Resources["kept"] = Res("t:x:Infra");
        p.AddAppResource("renamed", Res(App, new() { ["containerAppName"] = "same" }));
        var state = "{\"deployment\":{\"resources\":[" + string.Join(",",
            Resource("t:x:Infra", "kept"),
            Resource("t:x:Infra", "gone"),
            Resource(Config, "config", DependsOn("t:x:Infra", "kept"), """{"metadata":{"name":"c"},"data":{"a":"${b}"},"__defaults":[]}"""),
            Resource(Deployment, "deployment", DependsOn(Config, "config"), """{"metadata":{"name":"d"}}"""),
            Resource(Config, "orphan", DependsOn("t:x:Infra", "gone")),
            Resource(Deployment, "needsOrphan", DependsOn(Config, "orphan")),
            Resource(App, "oldName", inputs: """{"containerAppName":"Same","azureApiVersion":"1"}"""),
            Resource(App, "removedApp", inputs: """{"containerAppName":"other","azureApiVersion":"1"}"""),
            Resource(App, "failed", ""","initErrors":["x"]""", """{"containerAppName":"failed"}""")) + "]}}";

        var removed = p.RemovedWorkloads(state);

        Assert.Equal(["config", "deployment", "removedApp"], removed.Keys.Order());
        p.Resources["x"] = removed["config"];
        p.Resources["y"] = removed["deployment"];
        p.Resources["z"] = removed["removedApp"];
        var yaml = p.ToYaml("p", "d");
        Assert.Contains("\"${kept}\"", yaml);
        Assert.Contains("\"${config}\"", yaml);
        Assert.Contains("$${b}", yaml);
        Assert.DoesNotContain("__defaults", yaml);
        Assert.DoesNotContain("azureApiVersion", yaml);
    }

    [Fact]
    public void A_removed_workload_is_not_kept_when_something_else_takes_its_place()
    {
        const string Deployment = "kubernetes:apps/v1:Deployment";
        const string Claim = "kubernetes:core/v1:PersistentVolumeClaim";
        const string App = "azure-native:app:ContainerApp";
        const string Job = "azure-native:app:Job";
        static string Resource(string type, string name, string inputs = "{}", string extra = "") =>
            "{\"urn\":\"urn:pulumi:dev::p::" + type + "::" + name + "\",\"inputs\":" + inputs + extra + "}";
        var p = new PulumiProgram();
        p.Resources["data"] = Res(Claim, new() { ["metadata"] = new Dictionary<string, object?> { ["name"] = "data" } });
        p.AddAppResource("existing", Res(App, new() { ["containerAppName"] = "taken-over" }));
        p.AddAppResource("successor", new Dictionary<string, object?>
        {
            ["type"] = Job,
            ["properties"] = new Dictionary<string, object?> { ["jobName"] = "successor" },
            ["options"] = new Dictionary<string, object?> { ["aliases"] = new List<object?> { new Dictionary<string, object?> { ["name"] = "aliased" } } },
        });
        p.Variables["variable"] = "x";
        var state = "{\"deployment\":{\"resources\":[" + string.Join(",",
            Resource(Claim, "data"),
            Resource(App, "existing"),
            Resource(Job, "successor"),
            Resource(Deployment, "oldDatabase", "{\"metadata\":{\"name\":\"old\"}}", ",\"dependencies\":[\"urn:pulumi:dev::p::" + Claim + "::data\"]"),
            Resource(App, "before", "{\"containerAppName\":\"taken-over\"}"),
            Resource(App, "aliased"),
            Resource(App, "variable"),
            Resource(App, "both"),
            Resource(Job, "both"),
            Resource(App, "removed", "{\"containerAppName\":\"removed\"}")) + "]}}";

        Assert.Equal(["removed"], p.RemovedWorkloads(state).Keys);
    }

    [Fact]
    public void An_app_whose_rollout_failed_is_still_ordered_after_what_it_depended_on()
    {
        var p = new PulumiProgram();
        p.AddAppResource("reader", Res("t:x:App"));
        p.Resources["secrets"] = Res("t:x:Infra");

        var plan = p.PlanProvision("p", "d", new HashSet<string> { "t:x:App::reader", "t:x:Infra::secrets" }, [],
            unfinished: new HashSet<string> { "t:x:App::reader" },
            oldDependencies: new Dictionary<string, HashSet<string>> { ["t:x:App::reader"] = ["t:x:Infra::secrets"] });

        Assert.Contains("\"${secrets}\"", plan.ProvisionYaml);
        Assert.DoesNotContain(plan.ExtraTargets, t => t.Name == "reader");
    }

    [Theory]
    [InlineData("null", true)]
    [InlineData("04da6b54-80e4-46f7-96ec-b56ff0331ba9", true)]
    [InlineData("""{"url":"04da6b54-80e4-46f7-96ec-b56ff0331ba9"}""", true)]
    [InlineData("https://api.example/", false)]
    [InlineData("", false)]
    public void Outputs_of_resources_that_do_not_exist_yet_are_not_values(string output, bool unavailable) =>
        Assert.Equal(unavailable, PulumiOutputReference.IsUnavailable(output));

    private static async Task<bool> IsAvailable(string dir, Dictionary<string, string> env, string output) =>
        !PulumiOutputReference.IsUnavailable((await Pulumi(dir, env, "stack", "output", output)).Trim());

    private static async Task<string> Pulumi(string dir, Dictionary<string, string> env, params string[] args)
    {
        var psi = new ProcessStartInfo("pulumi") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in env) psi.Environment[k] = v;
        using var process = Process.Start(psi)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"pulumi {string.Join(' ', args)} failed: {await stderr}{await stdout}");
        return await stdout;
    }

    [Fact]
    public void An_aliased_resource_is_renamed_in_state_once()
    {
        var program = new PulumiProgram();
        program.Resources["zonenetLink"] = new Dictionary<string, object?>
        {
            ["type"] = "a:b:Link",
            ["options"] = new Dictionary<string, object?> { ["aliases"] = new List<object?> { "urn:pulumi:${pulumi.stack}::${pulumi.project}::a:b:Link::zoneLink" } },
        };

        Assert.Equal([("a:b:Link", "zoneLink", "zonenetLink")], program.PendingRenames(new HashSet<string> { "a:b:Link::zoneLink" }));
        Assert.Empty(program.PendingRenames(new HashSet<string> { "a:b:Link::zonenetLink" }));
        Assert.Empty(program.PendingRenames(new HashSet<string>()));
    }

    [Theory]
    [InlineData("a:b:Link")]
    [InlineData("a:b:Zone$a:b:Link")]
    public void A_state_rename_uses_the_old_urn_of_the_state(string oldTypes)
    {
        var program = new PulumiProgram();
        program.Resources["zonenetLink"] = new Dictionary<string, object?>
        {
            ["type"] = "a:b:Link",
            ["options"] = new Dictionary<string, object?> { ["aliases"] = new[] { $"urn:pulumi:${{pulumi.stack}}::${{pulumi.project}}::{oldTypes}::zoneLink" } },
        };
        var state = System.Text.Json.JsonSerializer.Serialize(new { deployment = new { resources = new[] { new { urn = $"urn:pulumi:dev::p::{oldTypes}::zoneLink" } } } });

        Assert.Equal([($"urn:pulumi:dev::p::{oldTypes}::zoneLink", "zonenetLink")], PulumiExtensions.StateRenames(program, state));
    }

}
