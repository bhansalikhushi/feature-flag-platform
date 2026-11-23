namespace FeatureFlags.Core.Entities;

/// <summary>The tenant. Every other entity belongs to exactly one organization.</summary>
public class Organization
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<Project> Projects { get; set; } = [];
}
