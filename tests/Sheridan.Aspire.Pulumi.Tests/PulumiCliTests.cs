using System.Diagnostics;
using System.Text;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>How the <c>pulumi</c> process is started and stopped.</summary>
public sealed class PulumiCliTests
{
    [Fact]
    public void The_cli_is_spoken_to_in_utf8_without_a_byte_order_mark()
    {
        var psi = PulumiCli.StartInfo(".", ["version"], env: null, redirectStdin: true);

        Assert.Equal(Encoding.UTF8.CodePage, psi.StandardOutputEncoding!.CodePage);
        Assert.Equal(Encoding.UTF8.CodePage, psi.StandardErrorEncoding!.CodePage);
        Assert.Equal(Encoding.UTF8.CodePage, psi.StandardInputEncoding!.CodePage);
        Assert.Empty(psi.StandardInputEncoding.GetPreamble());
        Assert.Null(PulumiCli.StartInfo(".", ["version"], env: null, redirectStdin: false).StandardInputEncoding);
    }

    [Theory]
    [InlineData("error: getting environment definition: [404] Not Found: Environment 'dev' not found", true)]
    [InlineData("error: getting environment definition: [401] Unauthorized", false)]
    [InlineData("error: Get \"https://api.pulumi.com/api/user\": dial tcp: lookup api.pulumi.com: no such host", false)]
    public void A_missing_esc_environment_is_told_from_other_failures(string line, bool missing) =>
        Assert.Equal(missing, PulumiCli.IsEnvironmentMissing(line));

    // The shell stands in for pulumi: it reports that it is ready once its trap is set.
    private static async Task<Process> ShellAsync(string script)
    {
        var psi = new ProcessStartInfo("sh") { RedirectStandardOutput = true };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(script);
        var process = Process.Start(psi)!;
        Assert.Equal("ready", await process.StandardOutput.ReadLineAsync());
        return process;
    }

    [Fact]
    public async Task A_cancelled_process_is_interrupted_and_may_finish_its_work()
    {
        if (OperatingSystem.IsWindows()) return;
        using var process = await ShellAsync("trap 'sleep 0.5; exit 3' INT; echo ready; while :; do sleep 0.1; done");

        await PulumiCli.StopAsync(process, TimeSpan.FromSeconds(30), alreadyInterrupted: false);

        Assert.True(process.HasExited);
        Assert.Equal(3, process.ExitCode);
    }

    [Fact]
    public async Task A_process_that_ignores_the_interrupt_is_killed_after_the_grace_period()
    {
        using var process = await ShellAsync(OperatingSystem.IsWindows()
            ? "echo ready; sleep 60"
            : "trap '' INT; echo ready; sleep 60");

        await PulumiCli.StopAsync(process, TimeSpan.FromSeconds(1), alreadyInterrupted: false);

        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task A_process_the_terminal_already_interrupted_is_not_interrupted_again()
    {
        if (OperatingSystem.IsWindows()) return;
        using var process = await ShellAsync("trap 'exit 3' INT; echo ready; sleep 1; exit 0");

        await PulumiCli.StopAsync(process, TimeSpan.FromSeconds(30), alreadyInterrupted: true);

        Assert.Equal(0, process.ExitCode);
    }
}
