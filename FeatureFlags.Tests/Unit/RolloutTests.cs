using FeatureFlags.Core.Evaluation;

namespace FeatureFlags.Tests.Unit;

public class RolloutTests
{
    private static readonly string[] Users = Enumerable.Range(0, 10_000).Select(i => $"user-{i}").ToArray();

    private static EvaluationResult Eval(int percentage, string? userId, string flag = "new-ui") =>
        FlagEvaluator.Evaluate(flag, true, [], percentage, new EvaluationContext { UserId = userId });

    // Reference values computed outside .NET. If these change, every live rollout gets reshuffled.
    [Theory]
    [InlineData("new-ui", "user-1", 82)]
    [InlineData("new-ui", "user-2", 39)]
    [InlineData("new-ui", "user-3", 0)]
    [InlineData("checkout", "user-1", 71)]
    public void Bucket_is_pinned(string flag, string user, int expected) =>
        Assert.Equal(expected, RolloutBucketer.Bucket(flag, user));

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(50)]
    [InlineData(90)]
    public void Share_of_users_included_is_close_to_the_percentage(int percentage)
    {
        var share = 100.0 * Users.Count(u => Eval(percentage, u).Value) / Users.Length;
        Assert.InRange(share, percentage - 1.5, percentage + 1.5);
    }

    [Fact]
    public void Raising_the_percentage_never_removes_a_user()
    {
        var at10 = Users.Where(u => Eval(10, u).Value).ToHashSet();
        var at30 = Users.Where(u => Eval(30, u).Value).ToHashSet();
        Assert.Subset(at30, at10);
    }

    [Fact]
    public void Different_flags_pick_different_users()
    {
        // Independent 50% rollouts should overlap on about half of each other, i.e. 25% of all users.
        var both = Users.Count(u => Eval(50, u, "flag-a").Value && Eval(50, u, "flag-b").Value);
        Assert.InRange(100.0 * both / Users.Length, 23.5, 26.5);
    }

    [Fact]
    public void Zero_percent_excludes_everyone_and_hundred_includes_everyone()
    {
        Assert.DoesNotContain(Users, u => Eval(0, u).Value);
        Assert.All(Users, u => Assert.True(Eval(100, u).Value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void Users_without_an_id_are_only_included_at_hundred_percent(string? userId)
    {
        Assert.Equal(EvaluationReason.RolloutExcluded, Eval(99, userId).Reason);
        Assert.True(Eval(100, userId).Value);
    }

    [Fact]
    public void Rollout_applies_only_to_users_who_match_the_rules()
    {
        TargetingRule[] rules = [new() { Conditions = [new() { Attribute = "plan", Values = ["pro"] }] }];
        EvaluationResult Run(string user, string plan, int percentage) => FlagEvaluator.Evaluate("new-ui", true, rules, percentage,
            new EvaluationContext { UserId = user, Attributes = new Dictionary<string, string> { ["plan"] = plan } });

        Assert.Equal(EvaluationReason.NoRuleMatch, Run("user-3", "free", 100).Reason);
        Assert.Equal(EvaluationReason.RuleMatch, Run("user-2", "pro", 50).Reason);
        var excluded = Run("user-1", "pro", 50);
        Assert.Equal(EvaluationReason.RolloutExcluded, excluded.Reason);
        Assert.Equal(0, excluded.MatchedRuleIndex);
    }
}
