namespace FeatureFlags.Core.Entities;

/// <summary>A feature flag, defined once per project. Its on/off state is per environment.</summary>
public class Flag
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public required string Key { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Project? Project { get; set; }
    public List<FlagState> States { get; set; } = [];
}
