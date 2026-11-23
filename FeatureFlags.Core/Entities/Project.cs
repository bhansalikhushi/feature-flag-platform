namespace FeatureFlags.Core.Entities;

public class Project
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public required string Key { get; set; }
    public required string Name { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Organization? Organization { get; set; }
    public List<Environment> Environments { get; set; } = [];
    public List<Flag> Flags { get; set; } = [];
}
