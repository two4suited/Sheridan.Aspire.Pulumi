using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.Logging;

namespace Sheridan.Aspire.Pulumi;

/// <summary>
/// The <c>pulumi-preview-&lt;stack&gt;</c> step: <c>pulumi preview --diff</c> of the program a deployment would run. It creates no
/// stack, ESC environment or backend directory, and runs no <c>pulumi</c> command that updates state.
/// </summary>
internal static class PulumiPreview
{
    /// <summary>Not part of <c>aspire deploy</c>: it runs only when asked for.</summary>
    public static PipelineStep CreateStep(PulumiStackResource resource, PipelineStep publish)
    {
        var preview = new PipelineStep
        {
            Name = $"pulumi-preview-{resource.Name}",
            Description = $"Run 'pulumi preview' for '{resource.Name}', changing nothing",
            Resource = resource,
            Action = ctx => RunAsync(ctx, resource),
        };
        preview.DependsOn(publish);
        return preview;
    }

    private static async Task RunAsync(PipelineStepContext ctx, PulumiStackResource resource)
    {
        // Generated again, so that the values that can't be resolved are reported: the preview may show them as removed.
        resource.Previewing = true;
        try
        {
            await PulumiExtensions.WriteProjectAsync(ctx, resource);
        }
        finally
        {
            resource.Previewing = false;
        }

        var skipped = await PreviewAsync(PulumiExtensions.ProjectDirectory(ctx, resource), resource, ctx.Logger, ctx.CancellationToken);
        if (skipped is not null)
            await ctx.ReportingStep.CompleteAsync(skipped, CompletionState.CompletedWithWarning, ctx.CancellationToken);
    }

    /// <summary>Previews the project written to <paramref name="dir"/>; returns why it could not, or null.</summary>
    internal static async Task<string?> PreviewAsync(string dir, PulumiStackResource resource, ILogger log, CancellationToken ct)
    {
        if (!resource.UsesLocalBackend && await PulumiCli.RunAsync(dir, ["whoami"], log, ct, env: resource.CliEnvironment) != 0)
            throw new InvalidOperationException("Not logged in to a Pulumi backend. Run 'pulumi login' (or set PULUMI_ACCESS_TOKEN) and retry.");

        // Opening a file backend whose directory is missing fails, and it has no stacks anyway.
        if (PulumiBackend.IsMissingFileBackend(resource.BackendUrl)
            || !await PulumiCli.TrySelectStackAsync(dir, resource.QualifiedStack, log, ct, resource.CliEnvironment))
            return await PreviewNewStackAsync(dir, resource, log, ct);

        if (!resource.UsesLocalBackend && resource.UsesDefaultEscEnvironment
            && !await PulumiCli.EnvironmentExistsAsync(dir, resource.QualifiedDefaultEscEnvironment, log, ct, env: resource.CliEnvironment))
        {
            log.LogWarning("ESC environment {Environment} doesn't exist (a deploy creates it, empty), so the preview runs without it.",
                resource.QualifiedDefaultEscEnvironment);
            var stackFile = Path.Combine(dir, $"Pulumi.{resource.StackName}.yaml");
            await File.WriteAllTextAsync(stackFile,
                PulumiBackend.RenderStackFile(null, resource.StackConfig, await File.ReadAllTextAsync(stackFile, ct)), ct);
        }

        await PulumiExtensions.ApplySecretConfigAsync(dir, resource, log, ct);
        await ReportSupersededAsync(dir, resource, log, ct);
        await PulumiCli.RunOrThrowAsync(dir, Arguments(resource.QualifiedStack), log, ct, env: resource.CliEnvironment);
        return null;
    }

    // A deployment drops these from the state before 'pulumi up' (which a preview must not do), so they show as deletes here.
    private static async Task ReportSupersededAsync(string dir, PulumiStackResource resource, ILogger log, CancellationToken ct)
    {
        if (resource.Program is not { Superseded.Count: > 0 } program) return;
        var state = PulumiExtensions.ParseStateResources(await PulumiExtensions.StateExportAsync(dir, resource, ct));
        foreach (var (type, name) in program.Superseded.Where(s => state.Contains($"{s.Type}::{s.Name}")))
            log.LogWarning(
                "The preview shows '{Name}' ({Type}) as deleted, but a deployment only drops it from the state: another resource has taken over its Azure object.",
                name, type);
    }

    private static string[] Arguments(string stack) => ["preview", "--diff", "--non-interactive", "--stack", stack];

    // 'pulumi preview' needs a stack. Rather than creating it, the program is previewed against an empty one in a temporary
    // file backend.
    private static async Task<string?> PreviewNewStackAsync(string dir, PulumiStackResource resource, ILogger log, CancellationToken ct)
    {
        var missing = $"The backend has no stack '{resource.QualifiedStack}' yet (if it was deployed, check which backend pulumi is logged in to).";
        if (resource.Program?.Resources.Values.Any(ReadsOtherStack) == true)
            return $"{missing} Its program reads another stack, so it can't be previewed before its first deployment.";

        log.LogWarning("{Missing} Everything is previewed as new, against a temporary empty backend; nothing is created. ESC environments are not applied.", missing);
        var temp = Directory.CreateTempSubdirectory("pulumi-preview-").FullName;
        try
        {
            var state = Directory.CreateDirectory(Path.Combine(temp, "state")).FullName;
            File.Copy(Path.Combine(dir, "Pulumi.yaml"), Path.Combine(temp, "Pulumi.yaml"));
            await File.WriteAllTextAsync(Path.Combine(temp, $"Pulumi.{resource.StackName}.yaml"),
                PulumiBackend.RenderStackFile(null, resource.StackConfig, null), ct);
            var env = new Dictionary<string, string>
            {
                ["PULUMI_BACKEND_URL"] = PulumiBackend.ToFileUrl(state),
                ["PULUMI_CONFIG_PASSPHRASE"] = Guid.NewGuid().ToString("N"),
            };
            await PulumiCli.RunOrThrowAsync(temp, ["stack", "init", resource.StackName, "--non-interactive"], log, ct, env: env);
            foreach (var (key, value) in resource.StackSecretConfig.Concat(resource.Program?.SecretValues ?? new Dictionary<string, string>()))
                await PulumiCli.RunOrThrowAsync(temp, ["config", "set", "--secret", "--non-interactive", "--stack", resource.StackName, "--", key],
                    log, ct, stdin: value + "\n", env: env);
            await PulumiCli.RunOrThrowAsync(temp, Arguments(resource.StackName), log, ct, env: env);
            return null;
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    private static bool ReadsOtherStack(object? definition) =>
        definition is IDictionary<string, object?> map && map.TryGetValue("type", out var type) && type as string == "pulumi:pulumi:StackReference";
}
