using FeatureFlags.Core.Evaluation;

namespace FeatureFlags.Core.Entities;

/// <summary>Whether a flag is on in a specific environment.</summary>
public class FlagState
{
    public Guid FlagId { get; set; }
    public Guid EnvironmentId { get; set; }
    public bool Enabled { get; set; }
    /// <summary>Targeting rules, stored as JSON. Empty means everyone gets the flag when it is enabled.</summary>
    public List<TargetingRule> Rules { get; set; } = [];
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Flag? Flag { get; set; }
    public Environment? Environment { get; set; }
}
