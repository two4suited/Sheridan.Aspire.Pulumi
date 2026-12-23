using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>
/// A test that runs the real Pulumi CLI: reported as skipped when <c>pulumi</c> is not on the PATH. A CLI that is
/// there but broken is not skipped, so the test fails.
/// </summary>
internal sealed class PulumiCliFactAttribute : FactAttribute
{
    public PulumiCliFactAttribute()
    {
        var file = OperatingSystem.IsWindows() ? "pulumi.exe" : "pulumi";
        var found = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => File.Exists(Path.Combine(dir, file)));
        if (!found) Skip = "The Pulumi CLI is not on the PATH.";
    }
}
