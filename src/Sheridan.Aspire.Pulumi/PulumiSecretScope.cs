using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi;

/// <summary>
/// Tracks the secret stack outputs read while it is open, so a compute environment can tell that a value it resolved (through
/// any chain of <c>ReferenceExpression</c>s, connection strings or custom value providers) is secret and keep it out of the
/// generated <c>Pulumi.yaml</c> (see <see cref="PulumiProgram.AddSecretValue"/>). Secret parameters are recognized by
/// <see cref="ReferencesSecretParameter"/> and, for values read directly, by <see cref="ContainsSecret"/>.
/// </summary>
public sealed class PulumiSecretScope : IDisposable
{
    private static readonly AsyncLocal<PulumiSecretScope?> Current = new();

    private readonly PulumiSecretScope? _parent;
    private readonly HashSet<string> _values = new(StringComparer.Ordinal);
    // Kept apart from _values: these do not make ReadSecret true, and IsWrittenTo does not fail on them (integrations
    // other than compute environment variables write parameter values into the program).
    private readonly HashSet<string> _parameterValues = new(StringComparer.Ordinal);

    private PulumiSecretScope(PulumiSecretScope? parent) => _parent = parent;

    /// <summary>Starts tracking in the current async flow. Scopes nest: a secret read in an inner scope is also seen by the outer ones.</summary>
    public static PulumiSecretScope Begin() => Current.Value = new(Current.Value);

    /// <summary>Whether a secret output was read while this scope was open.</summary>
    public bool ReadSecret
    {
        get { lock (_values) return _values.Count > 0; }
    }

    /// <summary>
    /// Whether <paramref name="value"/> contains a secret read while this scope was open (e.g. one an environment callback read
    /// itself), or the value of a secret parameter known to this scope or an enclosing one.
    /// </summary>
    public bool ContainsSecret(string value)
    {
        lock (_values)
            if (Contains(_values, value)) return true;
        for (var scope = this; scope is not null; scope = scope._parent)
            lock (scope._values)
                if (Contains(scope._parameterValues, value)) return true;
        return false;

        // A short secret only counts as the whole value: as a substring it would match unrelated ports and URLs.
        static bool Contains(HashSet<string> secrets, string value) =>
            secrets.Any(s => s.Length >= MinimumGuardedLength ? value.Contains(s, StringComparison.Ordinal) : s.Length > 0 && value == s);
    }

    /// <summary>
    /// Whether <paramref name="value"/> (an environment variable value: a parameter, <c>ReferenceExpression</c>, connection
    /// string, ...) is built from a secret parameter, at any depth. Endpoints are not followed: the address of a resource is
    /// not secret because its connection string is.
    /// </summary>
    public static bool ReferencesSecretParameter(object? value)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        return Walk(value);

        bool Walk(object? v) => v is not null && seen.Add(v) && v switch
        {
            ParameterResource p => p.Secret,
            EndpointReference or EndpointReferenceExpression => false,
            ReferenceExpression { IsConditional: true } c => Walk(c.WhenTrue) || Walk(c.WhenFalse),
            ReferenceExpression e => e.ValueProviders.Any(Walk),
            ConnectionStringReference c => Walk(c.Resource),
            IResourceWithConnectionString r => Walk(r.ConnectionStringExpression),
            IResource => false,
            IValueWithReferences r => r.References.Any(Walk),
            _ => false,
        };
    }

    /// <summary>
    /// Makes the values of the model's secret parameters known to <see cref="ContainsSecret"/>, so one an environment callback
    /// reads itself is recognized. A parameter without a value is skipped: nothing can have read it.
    /// </summary>
    internal async Task AddSecretParametersAsync(IEnumerable<IResource> resources, CancellationToken cancellationToken)
    {
        foreach (var parameter in resources.OfType<ParameterResource>().Where(p => p.Secret))
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(1)); // parameters are processed before the program is generated
                if (await parameter.GetValueAsync(timeout.Token) is { } value)
                    lock (_values) _parameterValues.Add(value);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // No value: resolving a variable that needs it fails on its own.
            }
        }
    }

    // Shorter values would match unrelated text; no real credential is that short.
    private const int MinimumGuardedLength = 8;

    /// <summary>
    /// Whether the generated program text holds a secret read in this scope as plain text: a compute environment or
    /// integration that writes resolved values without <see cref="PulumiProgram.AddSecretValue"/>.
    /// </summary>
    internal bool IsWrittenTo(string yaml)
    {
        // As PulumiProgram writes strings (JSON-escaped), with or without '${' escaped against interpolation.
        static string Written(string v) => System.Text.Json.JsonSerializer.Serialize(v)[1..^1];
        lock (_values)
            return _values.Any(s => s.Length >= MinimumGuardedLength &&
                (yaml.Contains(Written(s), StringComparison.Ordinal) || yaml.Contains(Written(s.Replace("${", "$${")), StringComparison.Ordinal)));
    }

    internal static void Record(string value)
    {
        for (var scope = Current.Value; scope is not null; scope = scope._parent)
            lock (scope._values) scope._values.Add(value);
    }

    public void Dispose() => Current.Value = _parent;
}
