using FeatureFlags.Api.Caching;
using FeatureFlags.Api.Data;
using FeatureFlags.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace FeatureFlags.Api.Endpoints;

public record CreateOrganizationRequest(string Name);
public record OrganizationResponse(Guid Id, string Name, DateTime CreatedAt);

public static class OrganizationEndpoints
{
    public static RouteGroupBuilder MapOrganizations(this RouteGroupBuilder g)
    {
        g.MapPost("/", async (CreateOrganizationRequest req, AppDbContext db) =>
        {
            if (!Validation.IsValidName(req.Name))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required (max 200 chars)."] });

            var org = new Organization { Name = req.Name.Trim() };
            db.Organizations.Add(org);
            await db.SaveChangesAsync();
            return Results.Created($"/v1/organizations/{org.Id}", ToResponse(org));
        });

        g.MapGet("/", async (AppDbContext db) =>
            await db.Organizations.AsNoTracking().OrderBy(o => o.CreatedAt).Select(o => ToResponse(o)).ToListAsync());

        g.MapGet("/{orgId:guid}", async (Guid orgId, AppDbContext db) =>
            await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orgId) is { } org
                ? Results.Ok(ToResponse(org))
                : Results.NotFound());

        g.MapPut("/{orgId:guid}", async (Guid orgId, CreateOrganizationRequest req, AppDbContext db) =>
        {
            if (!Validation.IsValidName(req.Name))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required (max 200 chars)."] });

            var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == orgId);
            if (org is null) return Results.NotFound();
            org.Name = req.Name.Trim();
            await db.SaveChangesAsync();
            return Results.Ok(ToResponse(org));
        });

        g.MapDelete("/{orgId:guid}", async (Guid orgId, AppDbContext db, EvaluationCache cache) =>
        {
            var deleted = await db.Organizations.Where(o => o.Id == orgId).ExecuteDeleteAsync();
            if (deleted > 0) await cache.InvalidateOrganizationAsync(orgId);
            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        });

        // Everything below is scoped to one organization (the tenant boundary).
        var org = g.MapGroup("/{orgId:guid}");
        org.MapProjects();

        return g;
    }

    private static OrganizationResponse ToResponse(Organization o) => new(o.Id, o.Name, o.CreatedAt);
}
