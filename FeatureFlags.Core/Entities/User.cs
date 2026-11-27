namespace FeatureFlags.Core.Entities;

/// <summary>Ordered by privilege: each role can do everything the ones before it can.</summary>
public enum Role
{
    /// <summary>Read only.</summary>
    Viewer,
    /// <summary>Create and change projects, environments and flags.</summary>
    Editor,
    /// <summary>Also delete things and manage users and keys.</summary>
    Admin,
}

/// <summary>A person who manages flags. Belongs to exactly one organization.</summary>
public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    /// <summary>Stored lowercase; unique across all organizations because it is the login name.</summary>
    public required string Email { get; set; }
    public string PasswordHash { get; set; } = "";
    public Role Role { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Organization? Organization { get; set; }
}
