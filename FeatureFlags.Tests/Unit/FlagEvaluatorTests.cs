using FeatureFlags.Core.Evaluation;

namespace FeatureFlags.Tests.Unit;

public class FlagEvaluatorTests
{
    private static EvaluationContext Ctx(params (string k, string v)[] attrs) => new()
    {
        UserId = "u1",
        Attributes = attrs.ToDictionary(a => a.k, a => a.v, StringComparer.OrdinalIgnoreCase),
    };

    private static TargetingRule Rule(params Condition[] c) => new() { Conditions = [.. c] };
    private static Condition In(string attr, params string[] v) => new() { Attribute = attr, Operator = ConditionOperator.In, Values = [.. v] };
    private static Condition NotIn(string attr, params string[] v) => new() { Attribute = attr, Operator = ConditionOperator.NotIn, Values = [.. v] };

    [Fact]
    public void Disabled_flag_is_off_even_when_rules_match()
    {
        var r = FlagEvaluator.Evaluate("f", false, [Rule(In("country", "US"))], 100, Ctx(("country", "US")));
        Assert.False(r.Value);
        Assert.Equal(EvaluationReason.Disabled, r.Reason);
    }

    [Fact]
    public void Enabled_flag_without_rules_is_on_for_everyone()
    {
        var r = FlagEvaluator.Evaluate("f", true, [], 100, Ctx());
        Assert.True(r.Value);
        Assert.Equal(EvaluationReason.Enabled, r.Reason);
    }

    [Fact]
    public void Matching_rule_turns_flag_on_and_reports_which_rule()
    {
        var rules = new[] { Rule(In("country", "DE")), Rule(In("plan", "pro")) };
        var r = FlagEvaluator.Evaluate("f", true, rules, 100, Ctx(("plan", "pro")));
        Assert.True(r.Value);
        Assert.Equal(EvaluationReason.RuleMatch, r.Reason);
        Assert.Equal(1, r.MatchedRuleIndex);
    }

    [Fact]
    public void No_matching_rule_means_off()
    {
        var r = FlagEvaluator.Evaluate("f", true, [Rule(In("country", "US"))], 100, Ctx(("country", "FR")));
        Assert.False(r.Value);
        Assert.Equal(EvaluationReason.NoRuleMatch, r.Reason);
    }

    [Fact]
    public void Conditions_within_a_rule_are_ANDed()
    {
        var rules = new[] { Rule(In("country", "US"), In("plan", "pro")) };
        Assert.True(FlagEvaluator.Evaluate("f", true, rules, 100, Ctx(("country", "US"), ("plan", "pro"))).Value);
        Assert.False(FlagEvaluator.Evaluate("f", true, rules, 100, Ctx(("country", "US"), ("plan", "free"))).Value);
    }

    [Fact]
    public void Rules_are_ORed()
    {
        var rules = new[] { Rule(In("country", "US")), Rule(In("role", "admin")) };
        Assert.True(FlagEvaluator.Evaluate("f", true, rules, 100, Ctx(("role", "admin"))).Value);
        Assert.True(FlagEvaluator.Evaluate("f", true, rules, 100, Ctx(("country", "US"))).Value);
        Assert.False(FlagEvaluator.Evaluate("f", true, rules, 100, Ctx(("country", "FR"), ("role", "viewer"))).Value);
    }

    [Fact]
    public void In_matches_any_of_several_values()
    {
        var rules = new[] { Rule(In("country", "US", "CA", "MX")) };
        Assert.True(FlagEvaluator.Evaluate("f", true, rules, 100, Ctx(("country", "CA"))).Value);
    }

    [Fact]
    public void NotIn_matches_when_value_is_outside_the_set()
    {
        var rules = new[] { Rule(NotIn("plan", "free")) };
        Assert.True(FlagEvaluator.Evaluate("f", true, rules, 100, Ctx(("plan", "pro"))).Value);
        Assert.False(FlagEvaluator.Evaluate("f", true, rules, 100, Ctx(("plan", "free"))).Value);
    }

    [Fact]
    public void Missing_attribute_fails_both_In_and_NotIn()
    {
        Assert.False(FlagEvaluator.Evaluate("f", true, [Rule(In("country", "US"))], 100, Ctx()).Value);
        Assert.False(FlagEvaluator.Evaluate("f", true, [Rule(NotIn("country", "US"))], 100, Ctx()).Value);
    }

    [Fact]
    public void Blank_attribute_value_counts_as_missing()
    {
        Assert.False(FlagEvaluator.Evaluate("f", true, [Rule(NotIn("plan", "free"))], 100, Ctx(("plan", "  "))).Value);
    }

    [Fact]
    public void Matching_ignores_case_in_names_and_values()
    {
        var rules = new[] { Rule(In("Country", "us")) };
        Assert.True(FlagEvaluator.Evaluate("f", true, rules, 100, Ctx(("COUNTRY", "US"))).Value);
    }

    [Fact]
    public void Empty_rule_never_matches()
    {
        var r = FlagEvaluator.Evaluate("f", true, [Rule()], 100, Ctx(("country", "US")));
        Assert.False(r.Value);
        Assert.Equal(EvaluationReason.NoRuleMatch, r.Reason);
    }
}
