using System.Security.Claims;
using System.Text.Json;
using FeatureFlags.Api.Auth;
using FeatureFlags.Api.Data;
using FeatureFlags.Core.Entities;

namespace FeatureFlags.Api.Auditing;

public static class Audit
{
    /// <summary>
    /// Adds an entry to the context without saving, so it commits (or fails) together with the change it describes.
    /// Pass only safe snapshots: never password or key hashes.
    /// </summary>
    public static void Record(this AppDbContext db, ClaimsPrincipal actor, Guid orgId, string action, Guid entityId,
        string entityName, object? before = null, object? after = null, string? environment = null) =>
        db.Record(actor.GetUserId(), actor.FindFirstValue(Claims.Email)!, orgId, action, entityId, entityName, before, after, environment);

    public static void Record(this AppDbContext db, Guid actorId, string actorEmail, Guid orgId, string action, Guid entityId,
        string entityName, object? before = null, object? after = null, string? environment = null) =>
        db.AuditEntries.Add(new AuditEntry
        {
            OrganizationId = orgId,
            ActorId = actorId,
            ActorEmail = actorEmail,
            Action = action,
            EntityId = entityId,
            EntityName = entityName,
            Environment = environment,
            Before = Snapshot(before),
            After = Snapshot(after),
        });

    private static string? Snapshot(object? value) =>
        value is null ? null : JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
}
