using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Sheridan.Aspire.Pulumi;

internal static class PulumiCli
{
    /// <summary>How long a cancelled <c>pulumi</c> has to stop on its own (cancel the update, release the lock) before it is killed.</summary>
    private static readonly TimeSpan StopGracePeriod = TimeSpan.FromMinutes(2);

    public static async Task<int> RunAsync(
        string workingDirectory,
        IEnumerable<string> args,
        ILogger logger,
        CancellationToken cancellationToken,
        string? stdin = null,
        IReadOnlyDictionary<string, string>? env = null,
        Action<string>? onLine = null)
    {
        var psi = StartInfo(workingDirectory, args, env, redirectStdin: stdin is not null);

        using var interrupt = TerminalInterrupt.Watch();
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the pulumi CLI. Is it installed and on PATH?");
        void Line(string? line)
        {
            if (line is null) return;
            logger.LogInformation("{Line}", line);
            onLine?.Invoke(line);
        }
        process.OutputDataReceived += (_, e) => Line(e.Data);
        process.ErrorDataReceived += (_, e) => Line(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            if (stdin is not null)
            {
                await process.StandardInput.WriteAsync(stdin.AsMemory(), cancellationToken);
                process.StandardInput.Close();
            }

            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            await StopAsync(process, StopGracePeriod, interrupt.Received);
            throw;
        }
        return process.ExitCode;
    }

    /// <summary>
    /// The CLI reads and writes UTF-8, whatever the console code page is (on Windows .NET would otherwise use the OEM one and
    /// silently change non-ASCII secrets and outputs).
    /// </summary>
    internal static ProcessStartInfo StartInfo(
        string workingDirectory, IEnumerable<string> args, IReadOnlyDictionary<string, string>? env, bool redirectStdin)
    {
        var psi = new ProcessStartInfo("pulumi")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = redirectStdin,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            // Without a byte order mark: it would become part of the value.
            StandardInputEncoding = redirectStdin ? new UTF8Encoding(false) : null,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PULUMI_SKIP_UPDATE_CHECK"] = "true";
        if (env is not null) foreach (var (k, v) in env) psi.Environment[k] = v;
        return psi;
    }

    /// <summary>
    /// Stops a cancelled process, so it does not keep changing infrastructure: interrupts it (pulumi then cancels the update
    /// and releases the stack lock) and kills it and its children if it is still running after <paramref name="grace"/>.
    /// </summary>
    /// <param name="alreadyInterrupted">
    /// True when the terminal has already interrupted it (Ctrl+C reaches the whole process group). A second interrupt would make
    /// pulumi exit at once, without finishing the cancellation. A SIGINT sent to this process alone looks the same: pulumi then
    /// gets no signal and is killed after the grace period.
    /// </param>
    internal static async Task StopAsync(Process process, TimeSpan grace, bool alreadyInterrupted)
    {
        // Windows has no signal that can be sent to a single child without a console of its own, but a Ctrl+C in a shared
        // console has already reached it.
        var interrupted = alreadyInterrupted;
        if (!interrupted && !OperatingSystem.IsWindows() && !process.HasExited)
            interrupted = SendSignal(process.Id, SigInt) == 0;
        if (interrupted && await ExitsWithinAsync(process, grace)) return;

        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException)
        {
            // Stopping is best effort (it may be exiting already); the caller still has to see the cancellation.
        }
        await ExitsWithinAsync(process, TimeSpan.FromSeconds(10));
    }

    private static async Task<bool> ExitsWithinAsync(Process process, TimeSpan time)
    {
        using var timeout = new CancellationTokenSource(time);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private const int SigInt = 2;

    [DllImport("libc", EntryPoint = "kill")]
    private static extern int SendSignal(int processId, int signal);

    /// <summary>Notes whether this process got SIGINT (which it leaves to its normal handling).</summary>
    private sealed class TerminalInterrupt : IDisposable
    {
        private PosixSignalRegistration? _registration;
        private volatile bool _received;

        public bool Received => _received;

        public static TerminalInterrupt Watch()
        {
            var watch = new TerminalInterrupt();
            watch._registration = PosixSignalRegistration.Create(PosixSignal.SIGINT, _ => watch._received = true);
            return watch;
        }

        public void Dispose() => _registration?.Dispose();
    }

    public static async Task RunOrThrowAsync(
        string workingDirectory,
        IEnumerable<string> args,
        ILogger logger,
        CancellationToken cancellationToken,
        string? stdin = null,
        IReadOnlyDictionary<string, string>? env = null,
        Action<string>? onLine = null)
    {
        var list = args.ToList();
        var nameTaken = false;
        var code = await RunAsync(workingDirectory, list, logger, cancellationToken, stdin, env, line =>
        {
            if (IsNameTaken(line)) nameTaken = true;
            onLine?.Invoke(line);
        });
        if (code != 0)
            throw new InvalidOperationException(
                $"'pulumi {string.Join(' ', list)}' failed with exit code {code}." + (nameTaken ? $" {NameTakenHint}" : ""));
    }

    // As long as the Sandboxes package waits between tries for its role assignment (30 seconds); each try also runs an update.
    internal const int MaxUpRetries = 10;
    internal static readonly TimeSpan UpRetryDelay = TimeSpan.FromSeconds(30);

    internal const int MaxDestroyRetries = 5;
    internal static readonly TimeSpan DestroyRetryDelay = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Errors of Microsoft Graph that pass by themselves. Pulumi deletes Entra ID resources in parallel, which Entra ID can
    /// refuse, and an object that was just changed may not be found for a moment. The <c>azuread</c> provider retries neither.
    /// </summary>
    internal static readonly string[] TransientDestroyErrors = ["Directory_ConcurrencyViolation", "Request_ResourceNotFound"];

    /// <summary>
    /// Runs an update, and runs it again while it fails with one of <paramref name="transientErrors"/> in its output
    /// (<see cref="PulumiProgram.RetryUpOn"/>). <paramref name="up"/> is given what to call with each line of output.
    /// </summary>
    internal static Task RetryUpAsync(
        Func<Action<string>, Task> up, IReadOnlyCollection<string> transientErrors, ILogger logger, CancellationToken cancellationToken,
        TimeSpan? delay = null) =>
        RetryAsync(up, "up", "a new role assignment causes until it takes effect", transientErrors, MaxUpRetries,
            delay ?? UpRetryDelay, logger, cancellationToken);

    /// <summary>Runs a destroy, and runs it again while it fails with one of <see cref="TransientDestroyErrors"/> in its output.</summary>
    internal static Task RetryDestroyAsync(
        Func<Action<string>, Task> destroy, ILogger logger, CancellationToken cancellationToken, TimeSpan? delay = null) =>
        RetryAsync(destroy, "destroy", "Entra ID can cause for a moment", TransientDestroyErrors, MaxDestroyRetries,
            delay ?? DestroyRetryDelay, logger, cancellationToken);

    private static async Task RetryAsync(
        Func<Action<string>, Task> run, string command, string cause, IReadOnlyCollection<string> transientErrors, int maxRetries,
        TimeSpan wait, ILogger logger, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            string? seen = null;
            try
            {
                await run(line => seen ??= transientErrors.FirstOrDefault(e => line.Contains(e, StringComparison.OrdinalIgnoreCase)));
                return;
            }
            catch (InvalidOperationException) when (seen is not null && attempt <= maxRetries)
            {
                logger.LogWarning("'pulumi {Command}' failed with \"{Error}\", which {Cause}. Running it again in {Seconds:n0} seconds (retry {Attempt} of {Max}). This does not fix any other error above.",
                    command, seen, cause, wait.TotalSeconds, attempt, maxRetries);
                await Task.Delay(wait, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Selects a stack that exists; false when the backend has none of that name. Any other failure (sign-in, network) throws.
    /// </summary>
    internal static async Task<bool> TrySelectStackAsync(
        string workingDirectory, string stack, ILogger logger, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? env = null)
    {
        var missing = false;
        var code = await RunAsync(workingDirectory, ["stack", "select", stack], logger, cancellationToken, env: env,
            onLine: line => { if (line.Contains("no stack named", StringComparison.OrdinalIgnoreCase)) missing = true; });
        if (code == 0) return true;
        return missing ? false : throw new InvalidOperationException($"'pulumi stack select {stack}' failed with exit code {code}.");
    }

    /// <summary>
    /// Whether an ESC environment can be read. What <c>pulumi env get</c> prints stays out of the log: it is the environment's
    /// values when there is one, and an error when there is none. Any other failure (sign-in, network) is logged.
    /// </summary>
    internal static async Task<bool> EnvironmentExistsAsync(
        string workingDirectory, string environment, ILogger logger, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? env = null)
    {
        // Both output streams add to it, each from its own thread.
        var lines = new ConcurrentQueue<string>();
        var code = await RunAsync(workingDirectory, ["env", "get", environment], NullLogger.Instance, cancellationToken, env: env, onLine: lines.Enqueue);
        if (code == 0) return true;
        if (!lines.Any(IsEnvironmentMissing))
            foreach (var line in lines)
                logger.LogInformation("{Line}", line);
        return false;
    }

    /// <summary>Whether a line of output reports an ESC environment that isn't there.</summary>
    internal static bool IsEnvironmentMissing(string line) => line.Contains("[404] Not Found", StringComparison.OrdinalIgnoreCase);

    internal const string NameTakenHint =
        "An Azure name looks taken. Names of resources such as storage accounts, registries and databases are shared by all " +
        "of Azure: add WithUniqueNames(\"<something of yours>\") to the stack before its first deployment, or pin the one name with WithAzureName.";

    /// <summary>Whether a line of output reports an Azure name that someone else already has.</summary>
    internal static bool IsNameTaken(string line) => NameTaken.IsMatch(line);

    // Codes and messages such as StorageAccountAlreadyTaken, VaultAlreadyExists, "name ... is already in use / not available".
    private static readonly Regex NameTaken = new(
        @"AlreadyTaken|AlreadyInUse|VaultAlreadyExists|NameAlreadyExists|ServiceAlreadyExists|NameNotAvailable|NameUnavailable|" +
        @"Website with given name .* already exists|\bname\b.*\b(already (taken|in use|used)|is not available(?! in))|DNS record .* already taken",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static async Task<string> CaptureAsync(string workingDirectory, IEnumerable<string> args, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? env = null)
    {
        var psi = StartInfo(workingDirectory, args, env, redirectStdin: false);

        using var interrupt = TerminalInterrupt.Watch();
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the pulumi CLI.");
        // Read without the token: the pipes stay drained while a cancelled process shuts down.
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            await StopAsync(process, StopGracePeriod, interrupt.Received);
            throw;
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"'pulumi {string.Join(' ', args)}' failed: {await stderr}");
        return (await stdout).Trim();
    }
}
