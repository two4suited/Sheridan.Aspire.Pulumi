namespace Sheridan.Aspire.Pulumi.Azure.AppContainers;

/// <summary>
/// When an event-triggered Container Apps job starts (azure-native <c>Job</c> <c>eventTriggerConfig.scale</c>). Pulumi counterpart of the
/// <c>EventTriggerConfig</c> customization in Aspire's <c>PublishAsAzureContainerAppJob</c>.
/// </summary>
public sealed class PulumiContainerAppJobScale
{
    internal List<Dictionary<string, object?>> Rules { get; } = [];

    /// <summary>Executions started per polling interval even without events. Defaults to 0.</summary>
    public int MinExecutions { get; set; }

    /// <summary>Most executions started per polling interval. Defaults to 10.</summary>
    public int MaxExecutions { get; set; } = 10;

    /// <summary>Seconds between polls of the rules. Unset keeps the Azure default (30).</summary>
    public int? PollingInterval { get; set; }

    /// <summary>Starts executions on a KEDA scaler of the given <paramref name="type"/> (e.g. <c>azure-servicebus</c>, <c>azure-queue</c>).</summary>
    /// <param name="name">Rule name.</param>
    /// <param name="type">KEDA scaler type.</param>
    /// <param name="metadata">Scaler metadata.</param>
    /// <param name="useEnvironmentIdentity">Authenticate the scaler with the environment's shared user-assigned identity (needs the AcrPull/identity setup, i.e. not <c>WithoutAcrPullRoleAssignment</c>); the identity must hold the data-plane role the scaler needs.</param>
    public PulumiContainerAppJobScale AddRule(string name, string type, IReadOnlyDictionary<string, string> metadata, bool useEnvironmentIdentity = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(metadata);
        if (Rules.Any(r => (string?)r["name"] == name)) throw new ArgumentException($"A scale rule named '{name}' already exists.", nameof(name));
        var rule = new Dictionary<string, object?> { ["name"] = name, ["type"] = type, ["metadata"] = metadata.ToDictionary(kv => kv.Key, kv => (object?)kv.Value) };
        if (useEnvironmentIdentity) rule["identity"] = PulumiContainerAppScale.IdentityToken;
        Rules.Add(rule);
        return this;
    }

    internal Dictionary<string, object?> ToProgram(string? identityRef)
    {
        if (Rules.Count == 0) throw new InvalidOperationException("An event-triggered job needs at least one scale rule.");
        if (MinExecutions < 0 || MaxExecutions < 1 || MaxExecutions < MinExecutions) throw new InvalidOperationException("MaxExecutions must be >= 1 and >= MinExecutions, which must be >= 0.");
        if (PollingInterval < 1) throw new InvalidOperationException("PollingInterval must be >= 1.");
        var rules = Rules.Select(configured =>
        {
            var rule = new Dictionary<string, object?>(configured);
            if (rule.TryGetValue("identity", out var id) && Equals(id, PulumiContainerAppScale.IdentityToken))
                rule["identity"] = identityRef ?? throw new InvalidOperationException($"Scale rule '{rule["name"]}' uses the environment identity, which is unavailable with WithoutAcrPullRoleAssignment.");
            return (object?)rule;
        }).ToList();
        var scale = new Dictionary<string, object?> { ["minExecutions"] = MinExecutions, ["maxExecutions"] = MaxExecutions, ["rules"] = rules };
        if (PollingInterval is { } p) scale["pollingInterval"] = p;
        return scale;
    }
}
