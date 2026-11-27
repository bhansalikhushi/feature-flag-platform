namespace FeatureFlags.Core.Evaluation;

public enum EvaluationReason
{
    /// <summary>The flag is switched off in this environment.</summary>
    Disabled,
    /// <summary>The flag is on and has no targeting rules, so everyone gets it.</summary>
    Enabled,
    /// <summary>The flag is on and at least one targeting rule matched.</summary>
    RuleMatch,
    /// <summary>The flag is on but has rules and none matched this user.</summary>
    NoRuleMatch,
    /// <summary>The user was eligible but falls outside the rollout percentage (or has no user id).</summary>
    RolloutExcluded,
}

public record EvaluationResult(bool Value, EvaluationReason Reason, int? MatchedRuleIndex = null);

/// <summary>Who is asking. Attribute names are case-insensitive, as are values when compared.</summary>
public class EvaluationContext
{
    public string? UserId { get; init; }
    public IReadOnlyDictionary<string, string> Attributes { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

public static class FlagEvaluator
{
    public static readonly IReadOnlySet<string> SupportedAttributes =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "country", "plan", "role" };

    /// <summary>
    /// Disabled flags are always off. Enabled flags with no rules are on for everyone.
    /// Enabled flags with rules are on only if any rule matches (OR across rules, AND within a rule).
    /// The rollout percentage then applies to whoever passed the rules.
    /// </summary>
    public static EvaluationResult Evaluate(string flagKey, bool enabled, IReadOnlyList<TargetingRule> rules,
        int rolloutPercentage, EvaluationContext context)
    {
        if (!enabled) return new(false, EvaluationReason.Disabled);
        if (rules.Count == 0) return Rollout(new(true, EvaluationReason.Enabled), flagKey, rolloutPercentage, context);

        for (var i = 0; i < rules.Count; i++)
            if (RuleMatches(rules[i], context))
                return Rollout(new(true, EvaluationReason.RuleMatch, i), flagKey, rolloutPercentage, context);

        return new(false, EvaluationReason.NoRuleMatch);
    }

    // At 100% no user id is needed. Below that, a user we can't identify can't be bucketed, so they're left out.
    private static EvaluationResult Rollout(EvaluationResult eligible, string flagKey, int percentage, EvaluationContext ctx)
    {
        var included = percentage >= 100
            || (!string.IsNullOrWhiteSpace(ctx.UserId) && RolloutBucketer.Bucket(flagKey, ctx.UserId) < percentage);
        return included ? eligible : eligible with { Value = false, Reason = EvaluationReason.RolloutExcluded };
    }

    // A rule with no conditions never matches: an empty rule is almost certainly a mistake,
    // and "match everyone" is already expressed by having no rules at all.
    private static bool RuleMatches(TargetingRule rule, EvaluationContext ctx) =>
        rule.Conditions.Count > 0 && rule.Conditions.All(c => ConditionMatches(c, ctx));

    // A missing attribute fails every condition, including NotIn: we can't claim a user
    // is "not in" a set when we don't know anything about them.
    private static bool ConditionMatches(Condition c, EvaluationContext ctx)
    {
        if (!TryGet(ctx, c.Attribute, out var actual)) return false;
        var inSet = c.Values.Any(v => string.Equals(v, actual, StringComparison.OrdinalIgnoreCase));
        return c.Operator == ConditionOperator.In ? inSet : !inSet;
    }

    private static bool TryGet(EvaluationContext ctx, string name, out string value)
    {
        foreach (var (k, v) in ctx.Attributes)
        {
            if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(v))
            {
                value = v;
                return true;
            }
        }
        value = "";
        return false;
    }
}
