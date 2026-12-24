using System.ComponentModel;
using System.Diagnostics;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.Logging;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>Runs the command-line tools the compute environments need while deploying (<c>az</c>, <c>kubectl</c>).</summary>
internal static class CommandLineTool
{
    private static readonly SemaphoreSlim RegistryLogin = new(1, 1);

    /// <summary>Runs a tool found on PATH and returns its exit code with everything it wrote. Throws <see cref="CommandLineToolNotFoundException"/> when it is not installed.</summary>
    public static async Task<(int ExitCode, string Output)> RunAsync(string tool, IEnumerable<string> args, CancellationToken cancellationToken)
    {
        // Process.Start only finds .exe files by a bare name on Windows, and the Azure CLI is az.cmd there.
        var file = OperatingSystem.IsWindows()
            ? FindOnPath(tool, Environment.GetEnvironmentVariable("PATH"), Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD")
            : tool;
        if (file is null) throw new CommandLineToolNotFoundException(tool);

        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);

        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (Win32Exception e)
        {
            throw new CommandLineToolNotFoundException(tool, e);
        }
        if (process is null) throw new CommandLineToolNotFoundException(tool);

        using (process)
        {
            // Together: a tool that fills one pipe while the other is being read to its end would block.
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            await Task.WhenAll(output, error);
            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await output + await error);
        }
    }

    /// <summary>The full path of a tool on a Windows PATH, trying each extension of <paramref name="pathExt"/> per directory; null when there is none.</summary>
    internal static string? FindOnPath(string tool, string? path, string pathExt) =>
        (from directory in (path ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
         from extension in pathExt.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
         let candidate = Path.Combine(directory.Trim('"'), tool + extension)
         where File.Exists(candidate)
         select candidate).FirstOrDefault();

    /// <summary>Logs the container runtime in to an environment's registry (<c>az acr login</c>).</summary>
    public static async Task LoginToRegistryAsync(PipelineStepContext context, PulumiOutputReference registryName, PulumiOutputReference subscriptionId)
    {
        var registry = await RequireAsync(registryName);
        var subscription = await RequireAsync(subscriptionId);
        int exit;
        string output;
        // One at a time: the steps of several environments run together, and Docker's credential store (the macOS
        // keychain, say) refuses one of two logins that save at once.
        await RegistryLogin.WaitAsync(context.CancellationToken);
        try
        {
            (exit, output) = await RunAsync("az", ["acr", "login", "--name", registry, "--subscription", subscription], context.CancellationToken);
        }
        finally
        {
            RegistryLogin.Release();
        }
        if (exit != 0)
            throw new InvalidOperationException($"'az acr login' failed (run 'az login' first): {output}");
        context.Logger.LogInformation("Logged in to registry {Registry}", registry);

        async Task<string> RequireAsync(PulumiOutputReference output) =>
            await output.GetValueAsync(context.CancellationToken) is { Length: > 0 } value
                ? value
                : throw new InvalidOperationException($"Output '{output.OutputName}' of stack '{output.Stack.Name}' is empty, so the container registry to log in to is unknown.");
    }
}

/// <summary>A command-line tool the deployment needs is not installed, or not on PATH.</summary>
internal sealed class CommandLineToolNotFoundException(string tool, Exception? inner = null)
    : InvalidOperationException($"Failed to start '{tool}'. Is it installed and on PATH?", inner);
