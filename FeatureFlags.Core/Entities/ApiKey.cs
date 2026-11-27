namespace FeatureFlags.Core.Entities;

/// <summary>Lets an application evaluate flags in one environment. Only a hash of the key is stored.</summary>
public class ApiKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EnvironmentId { get; set; }
    public required string Name { get; set; }
    public required string Hash { get; set; }
    /// <summary>Last four characters, so people can tell keys apart.</summary>
    public required string Hint { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? RevokedAt { get; set; }

    public Environment? Environment { get; set; }
}
