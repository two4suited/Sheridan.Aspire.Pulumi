using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public sealed class SecretsProviderTests
{
    [Theory]
    [InlineData("passphrase")]
    [InlineData("default")]
    [InlineData("azurekeyvault://vault.vault.azure.net/keys/pulumi")]
    [InlineData("awskms://alias/pulumi?region=eu-west-1")]
    [InlineData("gcpkms://projects/p/locations/l/keyRings/r/cryptoKeys/k")]
    [InlineData("hashivault://pulumi")]
    public void A_secrets_provider_is_passed_when_the_stack_is_created(string provider)
    {
        var builder = DistributedApplication.CreateBuilder();
        var stack = builder.AddPulumiStack("infra", "dev").WithSecretsProvider(provider);

        Assert.Equal(["--secrets-provider", provider], PulumiSecretsProvider.CreateArgs(stack.Resource));
    }

    [Theory]
    [InlineData("")]
    [InlineData("azurekeyvault://")]
    [InlineData("vault.vault.azure.net/keys/pulumi")]
    [InlineData("--yes")]
    public void Anything_else_is_rejected(string provider)
    {
        var builder = DistributedApplication.CreateBuilder();
        Assert.ThrowsAny<ArgumentException>(() => builder.AddPulumiStack("infra", "dev").WithSecretsProvider(provider));
    }

    [Fact]
    public void Without_one_nothing_is_passed()
    {
        var builder = DistributedApplication.CreateBuilder();
        Assert.Empty(PulumiSecretsProvider.CreateArgs(builder.AddPulumiStack("infra", "dev").Resource));
    }

    [Fact]
    public void Key_vault_settings_are_read_from_the_state()
    {
        var (provider, settings) = PulumiSecretsProvider.FromExport(
            """{"deployment":{"secrets_providers":{"type":"cloud","state":{"url":"azurekeyvault://v/keys/k","encryptedkey":"abc="}}}}""");

        Assert.Equal("azurekeyvault://v/keys/k", provider);
        Assert.Equal(["secretsprovider: azurekeyvault://v/keys/k", "encryptedkey: abc="], settings);
    }

    [Theory]
    [InlineData("""{"deployment":{"secrets_providers":{"type":"service","state":{}}}}""")]
    [InlineData("""{"deployment":{}}""")]
    [InlineData("")]
    public void Other_states_need_no_settings(string export) => Assert.Empty(PulumiSecretsProvider.FromExport(export).Settings);
}

/// <summary>Sets environment variables that the <c>pulumi</c> processes inherit, so nothing else runs at the same time.</summary>
[CollectionDefinition(nameof(PulumiPipelineCollection), DisableParallelization = true)]
public sealed class PulumiPipelineCollection;

/// <summary>The real pipeline against a file backend, with a program that needs no cloud.</summary>
[Collection(nameof(PulumiPipelineCollection))]
public sealed partial class PulumiPipelineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pulumi-pipeline-").FullName;
    private readonly FakeVault _vault = new();
    private readonly Dictionary<string, string?> _previous = [];

    public PulumiPipelineTests()
    {
        foreach (var (name, value) in new[] { ("PULUMI_CONFIG_PASSPHRASE", "test"), ("VAULT_SERVER_URL", _vault.Url), ("VAULT_SERVER_TOKEN", "test") })
        {
            _previous[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    public void Dispose()
    {
        foreach (var (name, value) in _previous) Environment.SetEnvironmentVariable(name, value);
        _vault.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private string State => Path.Combine(_dir, "state");

    private sealed class Outputs(string name, string value) : Resource(name), IPulumiProgramContributor
    {
        public PulumiStackResource? Stack => null;

        public Task ContributeAsync(PulumiProgram program, PipelineStepContext context)
        {
            program.Outputs[Name] = value;
            return Task.CompletedTask;
        }
    }

    /// <summary>Runs one step as <c>aspire do</c> does, each time with a new output folder.</summary>
    private async Task<string> RunAsync(string step, string output = "first", string? provider = null, Action<PulumiStackResource>? configure = null)
    {
        var folder = Path.Combine(_dir, "out-" + Guid.NewGuid().ToString("N"));
        var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
        {
            Args = ["--operation", "publish", "--step", step, "--yes", "true", "--output-path", folder],
            DisableDashboard = true,
        });
        var stack = builder.AddPulumiStack("app", "dev").WithLocalBackend(State).WithConfig("app:token", "s3cr3t-value", secret: true);
        if (provider is not null) stack.WithSecretsProvider(provider);
        configure?.Invoke(stack.Resource);
        builder.AddResource(new Outputs("greeting", output));
        using var app = builder.Build();
        await app.RunAsync();
        return Directory.GetFiles(folder, "Pulumi.yaml", SearchOption.AllDirectories).Select(Path.GetDirectoryName).Single()!;
    }

    private string StateFile => Path.Combine(State, ".pulumi", "stacks", "app", "dev.json");

    private JsonNode SecretsProviders() => JsonNode.Parse(File.ReadAllText(StateFile))!["checkpoint"]!["latest"]!["secrets_providers"]!;

    [PulumiCliFact]
    public async Task Passphrase_settings_are_read_back_into_a_new_output_folder()
    {
        await RunAsync("deploy");
        var salt = SecretsProviders()["state"]!["salt"]!.GetValue<string>();

        var dir = await RunAsync("deploy", "second");
        Assert.Contains($"encryptionsalt: {salt}", File.ReadAllText(Path.Combine(dir, "Pulumi.dev.yaml")));
        Assert.Equal(salt, SecretsProviders()["state"]!["salt"]!.GetValue<string>());
    }

    [PulumiCliFact]
    public async Task A_key_provider_stays_across_new_output_folders()
    {
        await RunAsync("deploy", provider: "hashivault://pulumi");
        var providers = SecretsProviders().ToJsonString();
        Assert.Contains("hashivault://pulumi", providers);

        // Without WithSecretsProvider too: the settings come from the state, as for a stack made by hand.
        foreach (var provider in new[] { "hashivault://pulumi", null, "hashivault://another" })
        {
            var dir = await RunAsync("deploy", "second", provider);
            var file = File.ReadAllText(Path.Combine(dir, "Pulumi.dev.yaml"));
            Assert.Contains("secretsprovider: hashivault://pulumi", file);
            Assert.DoesNotContain("encryptionsalt", file);
            Assert.Equal(providers, SecretsProviders().ToJsonString());
        }

        var destroyed = await RunAsync("destroy");
        Assert.Contains("secretsprovider: hashivault://pulumi", File.ReadAllText(Path.Combine(destroyed, "Pulumi.dev.yaml")));
        Assert.DoesNotContain("pulumi:pulumi:Stack", File.ReadAllText(StateFile));
    }

    [Theory]
    [InlineData("environment:\n  - a/b\nencryptionsalt: old\nconfig:\n  x: y\n", "secretsprovider: s\nencryptedkey: k\nenvironment:\n  - a/b\nconfig:\n  x: y\n")]
    [InlineData("{}\n", "secretsprovider: s\nencryptedkey: k\n")]
    [InlineData("encryptedkey: k\nsecretsprovider: s\n", "encryptedkey: k\nsecretsprovider: s\n")]
    public void The_settings_in_a_stack_file_are_replaced(string file, string expected) =>
        Assert.Equal(expected, PulumiBackend.ReplaceSecretsSettings(file, ["secretsprovider: s", "encryptedkey: k"]));

    [Fact]
    public void A_provider_without_settings_leaves_none() =>
        Assert.Equal("{}\n", PulumiBackend.ReplaceSecretsSettings("encryptionsalt: old\n", []));

    private static PulumiStackResource Stack(string state, string? provider)
    {
        var builder = DistributedApplication.CreateBuilder();
        var stack = builder.AddPulumiStack("app", "dev").WithLocalBackend(state).WithConfig("app:token", "s3cr3t-value", secret: true);
        if (provider is not null) stack.WithSecretsProvider(provider);
        return stack.Resource;
    }

    [PulumiCliFact]
    public async Task A_kept_stack_file_does_not_move_a_stack_back_to_its_old_provider()
    {
        var kept = await RunAsync("deploy");
        var file = Path.Combine(kept, "Pulumi.dev.yaml");
        var old = File.ReadAllText(file);
        Assert.Contains("encryptionsalt: ", old);

        var elsewhere = Directory.CreateDirectory(Path.Combine(_dir, "elsewhere")).FullName;
        foreach (var name in new[] { "Pulumi.yaml", "Pulumi.dev.yaml" }) File.Copy(Path.Combine(kept, name), Path.Combine(elsewhere, name));
        var stack = Stack(State, null);
        await PulumiCli.RunOrThrowAsync(elsewhere, ["stack", "change-secrets-provider", "hashivault://pulumi", "--stack", "dev"],
            new Collected(), default, env: stack.CliEnvironment);

        await PulumiExtensions.ApplySecretConfigAsync(kept, stack, new Collected(), default);

        var updated = File.ReadAllText(file);
        Assert.Contains("secretsprovider: hashivault://pulumi", updated);
        Assert.DoesNotContain("encryptionsalt", updated);
        Assert.Contains("secure:", updated);
    }

    [PulumiCliFact]
    public async Task No_secret_is_set_when_a_key_is_wanted_and_there_are_no_settings()
    {
        var dir = await RunAsync("deploy");
        var state = JsonNode.Parse(File.ReadAllText(StateFile))!;
        state["checkpoint"]!["latest"]!.AsObject().Remove("secrets_providers");
        File.WriteAllText(StateFile, state.ToJsonString());
        var file = Path.Combine(dir, "Pulumi.dev.yaml");
        File.WriteAllText(file, "{}\n");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PulumiExtensions.ApplySecretConfigAsync(dir, Stack(State, "hashivault://pulumi"), new Collected(), default));

        Assert.Contains("change-secrets-provider", error.Message);
        Assert.Equal("{}\n", File.ReadAllText(file));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("passphrase", true)]
    [InlineData("default", true)]
    [InlineData("hashivault://pulumi", false)]
    public void A_missing_passphrase_matters_only_without_a_key_service(string? provider, bool expected)
    {
        Environment.SetEnvironmentVariable("PULUMI_CONFIG_PASSPHRASE", null);
        var previous = Environment.GetEnvironmentVariable("PULUMI_CONFIG_PASSPHRASE_FILE");
        Environment.SetEnvironmentVariable("PULUMI_CONFIG_PASSPHRASE_FILE", null);
        try
        {
            Assert.Equal(expected, PulumiExtensions.MissesPassphrase(Stack(State, provider)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PULUMI_CONFIG_PASSPHRASE_FILE", previous);
        }
    }

    /// <summary>The two calls of HashiCorp Vault's transit engine, "encrypting" by adding a prefix.</summary>
    private sealed class FakeVault : IDisposable
    {
        private readonly HttpListener _listener = new();

        public string Url { get; }

        public FakeVault()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
            probe.Stop();
            _listener.Prefixes.Add(Url + "/");
            _listener.Start();
            _ = ServeAsync();
        }

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    var context = await _listener.GetContextAsync();
                    var body = await JsonNode.ParseAsync(context.Request.InputStream);
                    var data = context.Request.Url!.AbsolutePath.Contains("/encrypt/")
                        ? new JsonObject { ["ciphertext"] = "vault:v1:" + body!["plaintext"]!.GetValue<string>() }
                        : new JsonObject { ["plaintext"] = body!["ciphertext"]!.GetValue<string>()["vault:v1:".Length..] };
                    context.Response.ContentType = "application/json";
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(new JsonObject { ["data"] = data }.ToJsonString()));
                    context.Response.Close();
                }
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                // Disposed.
            }
        }

        public void Dispose() => _listener.Close();
    }
}
