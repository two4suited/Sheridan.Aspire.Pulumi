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
        if (!Found) Skip = NotFound;
    }

    internal const string NotFound = "The Pulumi CLI is not on the PATH.";

    internal static bool Found
    {
        get
        {
            var file = OperatingSystem.IsWindows() ? "pulumi.exe" : "pulumi";
            return (Environment.GetEnvironmentVariable("PATH") ?? "")
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Any(dir => File.Exists(Path.Combine(dir, file)));
        }
    }
}

/// <summary><see cref="PulumiCliFactAttribute"/> for a theory.</summary>
internal sealed class PulumiCliTheoryAttribute : TheoryAttribute
{
    public PulumiCliTheoryAttribute()
    {
        if (!PulumiCliFactAttribute.Found) Skip = PulumiCliFactAttribute.NotFound;
    }
}
