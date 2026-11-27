using FeatureFlags.Api.Auth;
using FeatureFlags.Api.Caching;
using FeatureFlags.Api.Data;
using FeatureFlags.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace FeatureFlags.Api.Endpoints;

public record UpdateOrganizationRequest(string Name);
public record OrganizationResponse(Guid Id, string Name, DateTime CreatedAt);

public static class OrganizationEndpoints
{
    public static RouteGroupBuilder MapOrganizations(this RouteGroupBuilder g)
    {
        // Organizations are created by registering (see AuthEndpoints); there is no cross-tenant list.
        var org = g.MapGroup("/{orgId:guid}").RequireAuthorization(Policies.Viewer).RequireOwnOrganization();

        org.MapGet("/", async (Guid orgId, AppDbContext db) =>
            await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orgId) is { } found
                ? Results.Ok(ToResponse(found))
                : Results.NotFound());

        org.MapPut("/", async (Guid orgId, UpdateOrganizationRequest req, AppDbContext db) =>
        {
            if (!Validation.IsValidName(req.Name))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required (max 200 chars)."] });

            var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == orgId);
            if (org is null) return Results.NotFound();
            org.Name = req.Name.Trim();
            await db.SaveChangesAsync();
            return Results.Ok(ToResponse(org));
        }).RequireAuthorization(Policies.Admin);

        org.MapDelete("/", async (Guid orgId, AppDbContext db, EvaluationCache cache) =>
        {
            var deleted = await db.Organizations.Where(o => o.Id == orgId).ExecuteDeleteAsync();
            if (deleted > 0) await cache.InvalidateOrganizationAsync(orgId);
            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        }).RequireAuthorization(Policies.Admin);

        // Everything below is scoped to one organization (the tenant boundary).
        org.MapUsers();
        org.MapProjects();

        return g;
    }

    private static OrganizationResponse ToResponse(Organization o) => new(o.Id, o.Name, o.CreatedAt);
}
