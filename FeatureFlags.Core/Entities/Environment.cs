namespace FeatureFlags.Core.Entities;

/// <summary>A deployment target within a project, e.g. "dev", "staging", "prod".</summary>
public class Environment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public required string Key { get; set; }
    public required string Name { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Project? Project { get; set; }
}
