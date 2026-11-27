namespace FeatureFlags.Core.Evaluation;

/// <summary>Everything about one flag in one environment that evaluation needs.</summary>
public record FlagConfig(bool Enabled, List<TargetingRule> Rules, int RolloutPercentage)
{
    /// <summary>A flag that has never been turned on in an environment.</summary>
    public static FlagConfig Off => new(false, [], 100);
}
