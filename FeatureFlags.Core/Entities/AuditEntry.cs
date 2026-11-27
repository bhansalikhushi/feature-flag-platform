namespace FeatureFlags.Core.Entities;

/// <summary>
/// One change made to something in an organization. Deliberately has no foreign keys:
/// history must outlive the things (and people) it describes.
/// </summary>
public class AuditEntry
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid OrganizationId { get; set; }
    public Guid ActorId { get; set; }
    public required string ActorEmail { get; set; }
    /// <summary>"{entity}.{verb}", e.g. "flag.state_changed".</summary>
    public required string Action { get; set; }
    public Guid EntityId { get; set; }
    /// <summary>The key, name or email the entity had at the time.</summary>
    public required string EntityName { get; set; }
    public string? Environment { get; set; }
    /// <summary>JSON snapshots. Null before a create and after a delete.</summary>
    public string? Before { get; set; }
    public string? After { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
