using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi;

/// <summary>
/// A value that is read from a Pulumi stack output once the stack has been (partially) deployed. A secret output resolves to
/// its real value, and is recorded in the open <see cref="PulumiSecretScope"/>s.
/// </summary>
public sealed class PulumiOutputReference(PulumiStackResource stack, string outputName) : IValueProvider, IManifestExpressionProvider
{
    /// <summary>The stack whose outputs this reads.</summary>
    public PulumiStackResource Stack => stack;

    /// <summary>The name of the stack output.</summary>
    public string OutputName => outputName;

    public string ValueExpression => $"{{{stack.Name}.outputs.{outputName}}}";

    // What the CLI writes for a value it could not compute (the engine's "unknown" sentinel).
    private const string UnknownValue = "04da6b54-80e4-46f7-96ec-b56ff0331ba9";

    // A targeted 'pulumi up' records an output of a resource it did not create as null or, on newer CLI versions (seen
    // with 3.277.0), as the unknown sentinel: "not available yet", not a value. 3.277.0 collapses a structured output
    // with an unknown member to the bare sentinel; matching it anywhere in the value is only defensive.
    // What 'pulumi stack output' prints instead of an output that is (wholly or partly) secret.
    private const string MaskedValue = "[secret]";

    internal static bool IsUnavailable(string value) => value == "null" || value.Contains(UnknownValue, StringComparison.Ordinal);

    public async ValueTask<string?> GetValueAsync(CancellationToken cancellationToken = default)
    {
        var dir = stack.ProjectDirectory
            ?? throw new InvalidOperationException($"Pulumi project for '{stack.Name}' has not been generated yet.");
        try
        {
            string[] args = ["stack", "output", outputName, "--stack", stack.QualifiedStack];
            // Only the masked read tells whether the output is secret; both run at once because callers resolve under a timeout.
            var masked = PulumiCli.CaptureAsync(dir, args, cancellationToken, stack.CliEnvironment);
            var shown = PulumiCli.CaptureAsync(dir, [.. args, "--show-secrets"], cancellationToken, stack.CliEnvironment);
            await Task.WhenAll(masked, shown);
            var value = await shown;
            if (IsUnavailable(value)) throw new PulumiOutputNotAvailableException(stack.Name, outputName);
            if ((await masked).Contains(MaskedValue, StringComparison.Ordinal)) PulumiSecretScope.Record(value);
            return value;
        }
        catch (InvalidOperationException e) when (e.Message.Contains("does not have output property", StringComparison.Ordinal))
        {
            throw new PulumiOutputNotAvailableException(stack.Name, outputName);
        }
    }

    public ValueTask<string?> GetValueAsync(ValueProviderContext context, CancellationToken cancellationToken = default) =>
        GetValueAsync(cancellationToken);
}

/// <summary>The stack has no such output yet, which is expected until the infrastructure behind it has been provisioned.</summary>
public sealed class PulumiOutputNotAvailableException(string stackName, string outputName)
    : InvalidOperationException($"output '{outputName}' of stack '{stackName}' isn't available yet (the stack hasn't created the resource behind it)")
{
}
