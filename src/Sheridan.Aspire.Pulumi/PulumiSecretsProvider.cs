using System.Text.Json.Nodes;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Logging;

namespace Sheridan.Aspire.Pulumi;

/// <summary>
/// The secrets provider of a stack (<c>WithSecretsProvider</c>). Pulumi keeps its settings in <c>Pulumi.&lt;stack&gt;.yaml</c>, which
/// is generated, so for a stack that exists they are read back from its state.
/// </summary>
public static class PulumiSecretsProvider
{
    private static readonly string[] KeyServices = ["awskms://", "azurekeyvault://", "gcpkms://", "hashivault://"];

    /// <summary>
    /// Sets the secrets provider a new stack is created with (<c>pulumi stack select --create --secrets-provider</c>): a key in
    /// <c>azurekeyvault://</c>, <c>awskms://</c>, <c>gcpkms://</c> or <c>hashivault://</c>, or <c>passphrase</c> or <c>default</c>.
    /// A stack that already exists keeps the provider in its state; change it with <c>pulumi stack change-secrets-provider</c>.
    /// </summary>
    public static IResourceBuilder<PulumiStackResource> WithSecretsProvider(
        this IResourceBuilder<PulumiStackResource> builder, string secretsProvider)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(secretsProvider);
        if (secretsProvider is not ("passphrase" or "default")
            && !KeyServices.Any(s => secretsProvider.StartsWith(s, StringComparison.Ordinal) && secretsProvider.Length > s.Length))
            throw new ArgumentException(
                $"'{secretsProvider}' is not a Pulumi secrets provider. Use 'passphrase', 'default' or a key URL starting with {string.Join(", ", KeyServices)}.",
                nameof(secretsProvider));
        builder.Resource.SecretsProvider = secretsProvider;
        return builder;
    }

    /// <summary>The arguments that <c>pulumi stack select --create</c> takes for it. Pulumi ignores them for a stack that exists.</summary>
    internal static string[] CreateArgs(PulumiStackResource resource) =>
        resource.SecretsProvider is { } provider ? ["--secrets-provider", provider] : [];

    /// <summary>Whether <c>WithSecretsProvider</c> names a key service, so that the stack needs no passphrase.</summary>
    internal static bool UsesKeyService(PulumiStackResource resource) =>
        resource.SecretsProvider is { } provider && KeyServices.Any(s => provider.StartsWith(s, StringComparison.Ordinal));

    /// <summary>
    /// Writes the provider settings in the state of an existing stack into its stack file, so that
    /// <c>pulumi config set --secret</c> doesn't fall back to a passphrase with a new salt (a new output folder has none), or
    /// move the stack back after <c>pulumi stack change-secrets-provider</c> (a kept file has the old ones). Only reads the state.
    /// </summary>
    internal static async Task RestoreAsync(string dir, PulumiStackResource resource, ILogger log, CancellationToken ct)
    {
        var path = Path.Combine(dir, $"Pulumi.{resource.StackName}.yaml");
        var content = File.Exists(path) ? await File.ReadAllTextAsync(path, ct) : "";

        var (provider, settings) = FromExport(await PulumiCli.CaptureAsync(
            dir, ["stack", "export", "--stack", resource.QualifiedStack], ct, resource.CliEnvironment));
        if (resource.SecretsProvider is { } wanted && wanted != "default" && provider is not null
            && !string.Equals(wanted.TrimEnd('/'), provider.TrimEnd('/'), StringComparison.Ordinal))
            log.LogWarning(
                "Stack '{Stack}' uses the secrets provider '{Actual}', not '{Wanted}'. WithSecretsProvider only applies when a stack is created; " +
                "to move this one, run 'pulumi stack change-secrets-provider'.", resource.QualifiedStack, provider, wanted);

        if (provider is null)
        {
            // 'pulumi config set --secret' would encrypt with a passphrase, and the next update would keep that.
            if (UsesKeyService(resource) && !PulumiBackend.HasSecretsSettings(content)
                && (resource.StackSecretConfig.Count > 0 || resource.Program?.SecretValues.Count > 0))
                throw new InvalidOperationException(
                    $"Neither the state of stack '{resource.QualifiedStack}' nor its stack file has settings for a secrets provider, so its secrets " +
                    $"would not be encrypted with '{resource.SecretsProvider}'. Run 'pulumi stack change-secrets-provider \"{resource.SecretsProvider}\"' " +
                    "for this stack and retry.");
            return;
        }

        var updated = PulumiBackend.ReplaceSecretsSettings(content, settings);
        if (updated != content) await File.WriteAllTextAsync(path, updated, ct);
    }

    /// <summary>
    /// The provider a stack export names (null when it names none) and the stack file lines for it; no lines for a provider
    /// that needs none (Pulumi Cloud's own).
    /// </summary>
    internal static (string? Provider, List<string> Settings) FromExport(string stackExportJson)
    {
        if (string.IsNullOrWhiteSpace(stackExportJson)
            || JsonNode.Parse(stackExportJson)?["deployment"]?["secrets_providers"] is not JsonObject providers)
            return (null, []);
        var state = providers["state"];
        var type = providers["type"]?.GetValue<string>();
        if (type == "passphrase" && state?["salt"]?.GetValue<string>() is { Length: > 0 } salt)
            return ("passphrase", [$"encryptionsalt: {salt}"]);
        if (type == "cloud" && state?["url"]?.GetValue<string>() is { Length: > 0 } url)
        {
            var settings = new List<string> { $"secretsprovider: {url}" };
            if (state["encryptedkey"]?.GetValue<string>() is { Length: > 0 } key) settings.Add($"encryptedkey: {key}");
            return (url, settings);
        }
        return (type, []);
    }
}
