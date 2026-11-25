namespace FeatureFlags.Core.Evaluation;

public enum ConditionOperator
{
    /// <summary>The user's attribute equals one of the listed values.</summary>
    In,
    /// <summary>The user's attribute is present and equals none of the listed values.</summary>
    NotIn,
}

/// <summary>One test against a single user attribute, e.g. country in [US, CA].</summary>
public class Condition
{
    public required string Attribute { get; set; }
    public ConditionOperator Operator { get; set; }
    public List<string> Values { get; set; } = [];
}

/// <summary>A rule matches when ALL of its conditions match (AND).</summary>
public class TargetingRule
{
    public List<Condition> Conditions { get; set; } = [];
}
