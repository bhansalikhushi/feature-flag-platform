using FeatureFlags.Api.Auditing;
using System.Security.Claims;
using FeatureFlags.Api.Auth;
using FeatureFlags.Api.Caching;
using FeatureFlags.Api.Data;
using FeatureFlags.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FeatureFlags.Api.Endpoints;

public record CreateProjectRequest(string Key, string Name);
public record UpdateProjectRequest(string Name);
public record ProjectResponse(Guid Id, Guid OrganizationId, string Key, string Name, DateTime CreatedAt);

public static class ProjectEndpoints
{
    public static RouteGroupBuilder MapProjects(this RouteGroupBuilder org)
    {
        var g = org.MapGroup("/projects");

        g.MapPost("/", async (Guid orgId, CreateProjectRequest req, AppDbContext db, ClaimsPrincipal actor) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (!Validation.IsValidKey(req.Key)) errors["key"] = ["Key must be lowercase letters, digits and hyphens."];
            if (!Validation.IsValidName(req.Name)) errors["name"] = ["Name is required (max 200 chars)."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            if (!await db.Organizations.AnyAsync(o => o.Id == orgId)) return Results.NotFound();

            var project = new Project { OrganizationId = orgId, Key = req.Key, Name = req.Name.Trim() };
            db.Projects.Add(project);
            db.Record(actor, orgId, "project.created", project.Id, project.Key, after: new { project.Name });
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Results.Conflict(new { error = $"Project key '{req.Key}' already exists in this organization." });
            }
            return Results.Created($"/v1/organizations/{orgId}/projects/{project.Id}", ToResponse(project));
        }).RequireAuthorization(Policies.Editor);

        g.MapGet("/", async (Guid orgId, AppDbContext db) =>
            await db.Projects.AsNoTracking().Where(p => p.OrganizationId == orgId)
                .OrderBy(p => p.Key).Select(p => ToResponse(p)).ToListAsync());

        g.MapGet("/{projectId:guid}", async (Guid orgId, Guid projectId, AppDbContext db) =>
            await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId && p.OrganizationId == orgId) is { } p
                ? Results.Ok(ToResponse(p))
                : Results.NotFound());

        g.MapPut("/{projectId:guid}", async (Guid orgId, Guid projectId, UpdateProjectRequest req, AppDbContext db, ClaimsPrincipal actor) =>
        {
            if (!Validation.IsValidName(req.Name))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required (max 200 chars)."] });

            var p = await db.Projects.FirstOrDefaultAsync(x => x.Id == projectId && x.OrganizationId == orgId);
            if (p is null) return Results.NotFound();
            db.Record(actor, orgId, "project.updated", p.Id, p.Key, new { p.Name }, new { Name = req.Name.Trim() });
            p.Name = req.Name.Trim();
            await db.SaveChangesAsync();
            return Results.Ok(ToResponse(p));
        }).RequireAuthorization(Policies.Editor);

        g.MapDelete("/{projectId:guid}", async (Guid orgId, Guid projectId, AppDbContext db, EvaluationCache cache, ClaimsPrincipal actor) =>
        {
            var p = await db.Projects.FirstOrDefaultAsync(x => x.Id == projectId && x.OrganizationId == orgId);
            if (p is null) return Results.NotFound();
            db.Projects.Remove(p);
            db.Record(actor, orgId, "project.deleted", p.Id, p.Key, before: new { p.Name });
            await db.SaveChangesAsync();
            await cache.InvalidateOrganizationAsync(orgId);
            return Results.NoContent();
        }).RequireAuthorization(Policies.Admin);

        // Resources owned by a project.
        var project = g.MapGroup("/{projectId:guid}");
        project.MapEnvironments();
        project.MapFlags();
        project.MapApiKeys();

        return org;
    }

    private static ProjectResponse ToResponse(Project p) => new(p.Id, p.OrganizationId, p.Key, p.Name, p.CreatedAt);
}
