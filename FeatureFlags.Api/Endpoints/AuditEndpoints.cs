using System.Text.Json;
using FeatureFlags.Api.Auth;
using FeatureFlags.Api.Data;
using FeatureFlags.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace FeatureFlags.Api.Endpoints;

public record AuditResponse(Guid Id, string ActorEmail, string Action, Guid EntityId, string EntityName,
    string? Environment, JsonElement? Before, JsonElement? After, DateTime CreatedAt);

public static class AuditEndpoints
{
    public static RouteGroupBuilder MapAudit(this RouteGroupBuilder org)
    {
        // Everything that happened in the organization, newest first, including deleted things.
        org.MapGet("/audit", (Guid orgId, [AsParameters] PageQuery paging, AppDbContext db) =>
            paging.ApplyAsync(Newest(db.AuditEntries.Where(a => a.OrganizationId == orgId)), ToResponse))
            .RequireAuthorization(Policies.Admin);

        // One flag's changes. Matched by id, so a new flag reusing a key doesn't inherit the old history.
        org.MapGet("/projects/{projectId:guid}/flags/{flagKey}/history", async (Guid orgId, Guid projectId, string flagKey,
            [AsParameters] PageQuery paging, AppDbContext db) =>
        {
            var flag = await db.Flags.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Key == flagKey && f.ProjectId == projectId && f.Project!.OrganizationId == orgId);
            if (flag is null) return Results.NotFound();
            return await paging.ApplyAsync(
                Newest(db.AuditEntries.Where(a => a.OrganizationId == orgId && a.EntityId == flag.Id)), ToResponse);
        });

        return org;
    }

    private static IQueryable<AuditEntry> Newest(IQueryable<AuditEntry> entries) =>
        entries.AsNoTracking().OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id);

    private static AuditResponse ToResponse(AuditEntry a) => new(a.Id, a.ActorEmail, a.Action, a.EntityId, a.EntityName,
        a.Environment, Json(a.Before), Json(a.After), a.CreatedAt);

    private static JsonElement? Json(string? json) => json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);
}
