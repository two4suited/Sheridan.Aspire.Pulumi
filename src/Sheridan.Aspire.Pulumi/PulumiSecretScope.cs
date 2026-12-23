namespace Sheridan.Aspire.Pulumi;

/// <summary>
/// Tracks the secret stack outputs read while it is open, so a compute environment can tell that a value it resolved (through
/// any chain of <c>ReferenceExpression</c>s, connection strings or custom value providers) is secret and keep it out of the
/// generated <c>Pulumi.yaml</c> (see <see cref="PulumiProgram.AddSecretValue"/>).
/// </summary>
public sealed class PulumiSecretScope : IDisposable
{
    private static readonly AsyncLocal<PulumiSecretScope?> Current = new();

    private readonly PulumiSecretScope? _parent;
    private readonly HashSet<string> _values = new(StringComparer.Ordinal);

    private PulumiSecretScope(PulumiSecretScope? parent) => _parent = parent;

    /// <summary>Starts tracking in the current async flow. Scopes nest: a secret read in an inner scope is also seen by the outer ones.</summary>
    public static PulumiSecretScope Begin() => Current.Value = new(Current.Value);

    /// <summary>Whether a secret output was read while this scope was open.</summary>
    public bool ReadSecret
    {
        get { lock (_values) return _values.Count > 0; }
    }

    /// <summary>Whether <paramref name="value"/> contains a secret read while this scope was open (e.g. one an environment callback read itself).</summary>
    public bool ContainsSecret(string value)
    {
        // A short secret only counts as the whole value: as a substring it would match unrelated ports and URLs.
        lock (_values)
            return _values.Any(s => Holds(value, s));
    }

    internal string[] Values
    {
        get { lock (_values) return [.. _values]; }
    }

    internal static bool Holds(string value, string secret) =>
        secret.Length >= MinimumGuardedLength
            ? value.Contains(secret, StringComparison.Ordinal) || value.Contains(Uri.EscapeDataString(secret), StringComparison.Ordinal)
            : secret.Length > 0 && value == secret;

    // Shorter values would match unrelated text; no real credential is that short.
    internal const int MinimumGuardedLength = 8;

    /// <summary>
    /// Whether the generated program text holds a secret read in this scope as plain text: a compute environment or
    /// integration that writes resolved values without <see cref="PulumiProgram.AddSecretValue"/>.
    /// </summary>
    internal bool IsWrittenTo(string yaml)
    {
        // As PulumiProgram writes strings (escaped), as they are or escaped against interpolation in either way it is done.
        static string Written(string v) => PulumiYaml.Quote(v)[1..^1];
        lock (_values)
            return _values.Any(s => s.Length >= MinimumGuardedLength &&
                (yaml.Contains(Written(s), StringComparison.Ordinal) || yaml.Contains(Written(s.Replace("${", "$${")), StringComparison.Ordinal) ||
                 yaml.Contains(Written(System.Text.RegularExpressions.Regex.Replace(s, @"\$(?=[${])", "$$$$")), StringComparison.Ordinal) ||
                 yaml.Contains(Uri.EscapeDataString(s), StringComparison.Ordinal)));
    }

    internal static void Record(string value)
    {
        for (var scope = Current.Value; scope is not null; scope = scope._parent)
            lock (scope._values) scope._values.Add(value);
    }

    public void Dispose() => Current.Value = _parent;
}
