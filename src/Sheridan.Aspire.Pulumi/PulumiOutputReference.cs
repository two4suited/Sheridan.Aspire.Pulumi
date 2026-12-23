using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi;

/// <summary>
/// A value that is read from a Pulumi stack output once the stack has been (partially) deployed. A secret output resolves to
/// its real value, and is recorded in the open <see cref="PulumiSecretScope"/>s.
/// </summary>
public sealed class PulumiOutputReference : IValueProvider, IManifestExpressionProvider
{
    private readonly PulumiStackResource? _stack;
    private readonly IPulumiProgramContributor? _owner;

    /// <summary>Reads an output of <paramref name="stack"/>.</summary>
    public PulumiOutputReference(PulumiStackResource stack, string outputName)
    {
        _stack = stack;
        OutputName = outputName;
    }

    /// <summary>
    /// Reads an output of the stack <paramref name="owner"/> is bound to. The stack is looked up when the reference is used, so it
    /// can be created before <c>WithPulumiStack</c> is called, or without it when the model has a single stack.
    /// </summary>
    public PulumiOutputReference(IPulumiProgramContributor owner, string outputName)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _owner = owner;
        OutputName = outputName;
    }

    /// <summary>The stack whose outputs this reads. Throws <see cref="PulumiStackNotBoundException"/> while the owning resource has none.</summary>
    public PulumiStackResource Stack => _stack ?? _owner!.Stack ?? throw new PulumiStackNotBoundException(_owner!.Name);

    /// <summary>The name of the stack output.</summary>
    public string OutputName { get; }

    // Never throws: Aspire reads it as soon as the reference is interpolated into a ReferenceExpression, which can be before the
    // owner is bound. It then names the owner; the value itself is always read from the stack.
    public string ValueExpression => $"{{{(_stack ?? _owner!.Stack)?.Name ?? _owner!.Name}.outputs.{OutputName}}}";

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
        var stack = Stack;
        var outputName = OutputName;
        var dir = stack.ProjectDirectory
            ?? throw new InvalidOperationException($"Pulumi project for '{stack.Name}' has not been generated yet. 'aspire run' does not read a deployed stack's outputs: " +
                "use RunAsEmulator, RunAsContainer, RunAsExisting or RunAsFoundryLocal where the resource has one, or pass the value only in publish mode.");
        try
        {
            string[] args = ["stack", "output", outputName, "--stack", stack.QualifiedStack];
            // Decrypt only what is secret: --show-secrets needs the stack's secrets provider (e.g. the passphrase), which
            // reading a plain output does not.
            var value = await PulumiCli.CaptureAsync(dir, args, cancellationToken, stack.CliEnvironment);
            var secret = value.Contains(MaskedValue, StringComparison.Ordinal);
            if (secret) value = await PulumiCli.CaptureAsync(dir, [.. args, "--show-secrets"], cancellationToken, stack.CliEnvironment);
            if (IsUnavailable(value)) throw new PulumiOutputNotAvailableException(stack.Name, outputName);
            if (secret) PulumiSecretScope.Record(value);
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
    /// <summary>The Aspire name of the stack.</summary>
    public string StackName { get; } = stackName;

    /// <summary>The name of the stack output.</summary>
    public string OutputName { get; } = outputName;
}
