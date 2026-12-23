using System.Globalization;
using System.Text.RegularExpressions;
using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi.Azure.Base;

/// <summary>
/// Turns a federated credential's issuer or subject into the string written to the program. Outputs of this stack do not exist
/// yet, so they become Pulumi expressions; everything else is resolved now, and secrets stay out of <c>Pulumi.yaml</c>.
/// </summary>
internal sealed class FederatedCredentialValueResolver(
    PulumiAzureUserAssignedIdentityResource identity, string credential, PulumiStackResource stack, PulumiProgram program,
    CancellationToken cancellationToken)
{
    public bool ReadsOwnOutput(object value) => Contains(value, v => v is PulumiOutputReference o && o.Stack == stack);

    private static bool Contains(object? value, Func<object, bool> match) => value switch
    {
        null => false,
        _ when match(value) => true,
        // Before IResourceWithConnectionString: a connection string parameter is both.
        ParameterResource => false,
        ConnectionStringReference c => Contains(c.Resource.ConnectionStringExpression, match),
        IResourceWithConnectionString r => Contains(r.ConnectionStringExpression, match),
        ReferenceExpression { IsConditional: true } c =>
            Contains(c.Condition, match) || Contains(c.WhenTrue, match) || Contains(c.WhenFalse, match),
        ReferenceExpression e => e.ValueProviders.Any(p => Contains(p, match)),
        _ => false,
    };

    public async Task<string> ResolveAsync(object value)
    {
        // Endpoints have no address at publish time, and reading one would wait forever.
        if (Contains(value, v => v is EndpointReference or EndpointReferenceExpression))
            throw Error("an endpoint of the app model cannot be used. Pass the URL, or a PulumiOutputReference.");

        // Another stack may not be deployed when this program is generated, and its output would be stale on a redeploy.
        if (Contains(value, v => v is PulumiOutputReference o && o.Stack != stack))
            throw Error($"an output of another stack cannot be used. Put both resources in stack '{stack.Name}', or pass a literal or a parameter.");

        switch (value)
        {
            case string literal:
                return PulumiAzureUserAssignedIdentityResource.Escape(literal);
            case PulumiOutputReference output when output.Stack == stack:
                return program.Outputs.GetValueOrDefault(output.OutputName) switch
                {
                    string expression => expression,
                    PulumiOutputReference alias when alias != output => await ResolveAsync(alias).ConfigureAwait(false),
                    _ => throw Error($"stack '{stack.Name}' declares no string output '{output.OutputName}'."),
                };
            case ConnectionStringReference reference when ReadsOwnOutput(reference):
                return await ResolveAsync(reference.Resource.ConnectionStringExpression).ConfigureAwait(false);
            case IResourceWithConnectionString resource when ReadsOwnOutput(resource):
                return await ResolveAsync(resource.ConnectionStringExpression).ConfigureAwait(false);
            case ReferenceExpression { IsConditional: true } conditional when ReadsOwnOutput(conditional):
                // The condition is compared now, so it can't be a value that only exists during deployment.
                if (ReadsOwnOutput(conditional.Condition!))
                    throw Error("a condition can't depend on an output of the same stack.");
                var condition = await conditional.Condition!.GetValueAsync(cancellationToken).ConfigureAwait(false);
                return await ResolveAsync(string.Equals(condition, conditional.MatchValue, StringComparison.OrdinalIgnoreCase)
                    ? conditional.WhenTrue! : conditional.WhenFalse!).ConfigureAwait(false);
            case ReferenceExpression { IsConditional: false } composite when ReadsOwnOutput(composite):
                if (composite.StringFormats.Any(f => f is not null))
                    throw Error("string formats can't be applied to values that are only known at deployment.");
                var args = new object?[composite.ValueProviders.Count];
                for (var i = 0; i < args.Length; i++)
                    args[i] = await ResolveAsync(composite.ValueProviders[i]).ConfigureAwait(false);
                // Pulumi would read "$" followed by "${x}" as the literal text "${x}".
                if (Regex.Matches(composite.Format, @"\$\{(\d+)").Any(m => args[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)] is string a && a.StartsWith("${", StringComparison.Ordinal)))
                    throw Error("a literal '$' cannot directly precede an output of the same stack.");
                // The arguments are already escaped; a literal "${" of the format reads "${{" there.
                return string.Format(CultureInfo.InvariantCulture, System.Text.RegularExpressions.Regex.Replace(composite.Format, @"\$(?=\$|\{\{)", "$$$$"), args);
            case IValueProvider provider:
                using (var secrets = PulumiSecretScope.Begin())
                {
                    var resolved = await provider.GetValueAsync(cancellationToken).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(resolved)) throw Error("a referenced value is empty.");
                    return secrets.ReadSecret || program.HoldsSecretParameter(provider, resolved)
                        ? program.AddSecretValue($"{identity.Id}{credential}", resolved)
                        : PulumiAzureUserAssignedIdentityResource.Escape(resolved);
                }
            default:
                throw Error($"a {value.GetType().Name} cannot be used.");
        }
    }

    private InvalidOperationException Error(string message) => new($"Federated credential '{credential}' of '{identity.Name}': {message}");
}
