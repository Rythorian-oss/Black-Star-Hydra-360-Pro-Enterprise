using System.Text.Json;
using System.IO;

namespace BlackStarHydra360.Engine;

/// <summary><!-- scaffold -->Scaffold documentation for record RepairRulePolicy.</summary>
public sealed record RepairRulePolicy(string Action, string RiskClass, string Reason);

/// <summary><!-- scaffold -->Scaffold documentation for class RepairPolicy.</summary>
public static class RepairPolicy
{
    /// <summary><!-- scaffold -->Scaffold documentation for field Rules.</summary>
    private static readonly Lazy<IReadOnlyDictionary<string, RepairRulePolicy>> Rules =
        new(LoadRules, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary><!-- scaffold -->Scaffold documentation for method ForRule.</summary>
    /// <param name="ruleId"><!-- scaffold -->Scaffold documentation for string parameter ruleId.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the RepairRulePolicy result.</returns>
    public static RepairRulePolicy ForRule(string ruleId) =>
        Rules.Value.TryGetValue(ruleId, out RepairRulePolicy? policy)
            ? policy
            : new RepairRulePolicy("fail", "unmapped", "No explicit policy mapping; automatic repair is denied.");

    /// <summary><!-- scaffold -->Scaffold documentation for method IsAutomaticallyActionable.</summary>
    /// <param name="ruleId"><!-- scaffold -->Scaffold documentation for string parameter ruleId.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the bool result.</returns>
    public static bool IsAutomaticallyActionable(string ruleId)
    {
        string action = ForRule(ruleId).Action;
        return action is "auto" or "generate";
    }

    private static Dictionary<string, RepairRulePolicy> LoadRules()
    {
        string policyPath = Path.Combine(AppContext.BaseDirectory, "policy.json");
        if (!File.Exists(policyPath))
            throw new FileNotFoundException($"Required repair policy is missing: '{policyPath}'.", policyPath);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(policyPath));
        JsonElement root = document.RootElement;
        if (!root.TryGetProperty("version", out JsonElement version) ||
            version.GetInt32() != 2 ||
            !root.TryGetProperty("defaults", out JsonElement defaults) ||
            !defaults.TryGetProperty("unmappedRule", out JsonElement unmapped) ||
            !string.Equals(unmapped.GetString(), "fail", StringComparison.OrdinalIgnoreCase) ||
            !root.TryGetProperty("rules", out JsonElement rulesElement) ||
            rulesElement.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("gates", out JsonElement gates) ||
            !gates.TryGetProperty("buildMustPassBeforeApply", out JsonElement buildGate) ||
            buildGate.ValueKind != JsonValueKind.True ||
            !gates.TryGetProperty("rollbackOnBuildFailure", out JsonElement rollbackPolicy) ||
            !string.Equals(rollbackPolicy.GetString(), "file", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Repair policy '{policyPath}' is invalid or weakens a mandatory build/rollback gate.");
        }

        Dictionary<string, RepairRulePolicy> rules = new(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in rulesElement.EnumerateObject())
        {
            JsonElement value = property.Value;
            string action = RequiredString(value, "action", policyPath);
            string riskClass = RequiredString(value, "riskClass", policyPath);
            string reason = value.TryGetProperty("reason", out JsonElement reasonValue)
                ? reasonValue.GetString() ?? string.Empty
                : string.Empty;

            if (action is not ("auto" or "generate" or "rename" or "suppress" or "manual" or "gate"))
                throw new InvalidDataException($"Unsupported action '{action}' for rule '{property.Name}' in '{policyPath}'.");

            if (action is "auto" or "generate" && riskClass != "A")
                throw new InvalidDataException($"Automatic rule '{property.Name}' must be Class A in '{policyPath}'.");

            if (action is "manual" or "gate" && string.IsNullOrWhiteSpace(reason))
                throw new InvalidDataException($"Manual/gated rule '{property.Name}' requires a reason in '{policyPath}'.");

            if (!rules.TryAdd(property.Name, new RepairRulePolicy(action, riskClass, reason)))
                throw new InvalidDataException($"Duplicate rule '{property.Name}' in '{policyPath}'.");
        }

        return rules;
    }

    private static string RequiredString(JsonElement element, string propertyName, string policyPath)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new InvalidDataException($"Policy entries in '{policyPath}' require '{propertyName}'.");
        }

        return value.GetString()!;
    }
}
