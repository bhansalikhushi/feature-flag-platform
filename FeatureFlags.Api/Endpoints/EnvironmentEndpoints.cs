using FeatureFlags.Api.Auditing;
using System.Security.Claims;
using FeatureFlags.Api.Auth;
using FeatureFlags.Api.Caching;
using FeatureFlags.Api.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Environment = FeatureFlags.Core.Entities.Environment;

namespace FeatureFlags.Api.Endpoints;

public record CreateEnvironmentRequest(string Key, string Name);
public record EnvironmentResponse(Guid Id, Guid ProjectId, string Key, string Name, DateTime CreatedAt);

public static class EnvironmentEndpoints
{
    public static RouteGroupBuilder MapEnvironments(this RouteGroupBuilder project)
    {
        var g = project.MapGroup("/environments");

        g.MapPost("/", async (Guid orgId, Guid projectId, CreateEnvironmentRequest req, AppDbContext db, ClaimsPrincipal actor) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (!Validation.IsValidKey(req.Key)) errors["key"] = ["Key must be lowercase letters, digits and hyphens."];
            if (!Validation.IsValidName(req.Name)) errors["name"] = ["Name is required (max 200 chars)."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            if (!await db.Projects.AnyAsync(p => p.Id == projectId && p.OrganizationId == orgId)) return Results.NotFound();

            var env = new Environment { ProjectId = projectId, Key = req.Key, Name = req.Name.Trim() };
            db.Environments.Add(env);
            db.Record(actor, orgId, "environment.created", env.Id, env.Key, after: new { env.Name });
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Results.Conflict(new { error = $"Environment key '{req.Key}' already exists in this project." });
            }
            return Results.Created($"/v1/organizations/{orgId}/projects/{projectId}/environments/{env.Id}", ToResponse(env));
        }).RequireAuthorization(Policies.Editor);

        g.MapGet("/", (Guid orgId, Guid projectId, [AsParameters] PageQuery paging, AppDbContext db) =>
            paging.ApplyAsync(db.Environments.AsNoTracking()
                .Where(e => e.ProjectId == projectId && e.Project!.OrganizationId == orgId)
                .OrderBy(e => e.Key), ToResponse));

        g.MapDelete("/{envId:guid}", async (Guid orgId, Guid projectId, Guid envId, AppDbContext db, EvaluationCache cache,
            ClaimsPrincipal actor) =>
        {
            var env = await db.Environments
                .FirstOrDefaultAsync(e => e.Id == envId && e.ProjectId == projectId && e.Project!.OrganizationId == orgId);
            if (env is null) return Results.NotFound();
            db.Environments.Remove(env);
            db.Record(actor, orgId, "environment.deleted", env.Id, env.Key, before: new { env.Name });
            await db.SaveChangesAsync();
            await cache.InvalidateOrganizationAsync(orgId);
            return Results.NoContent();
        }).RequireAuthorization(Policies.Admin);

        return project;
    }

    private static EnvironmentResponse ToResponse(Environment e) => new(e.Id, e.ProjectId, e.Key, e.Name, e.CreatedAt);
}
