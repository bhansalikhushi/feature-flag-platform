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

        g.MapPost("/", async (Guid orgId, Guid projectId, CreateEnvironmentRequest req, AppDbContext db) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (!Validation.IsValidKey(req.Key)) errors["key"] = ["Key must be lowercase letters, digits and hyphens."];
            if (!Validation.IsValidName(req.Name)) errors["name"] = ["Name is required (max 200 chars)."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            if (!await db.Projects.AnyAsync(p => p.Id == projectId && p.OrganizationId == orgId)) return Results.NotFound();

            var env = new Environment { ProjectId = projectId, Key = req.Key, Name = req.Name.Trim() };
            db.Environments.Add(env);
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Results.Conflict(new { error = $"Environment key '{req.Key}' already exists in this project." });
            }
            return Results.Created($"/v1/organizations/{orgId}/projects/{projectId}/environments/{env.Id}", ToResponse(env));
        }).RequireAuthorization(Policies.Editor);

        g.MapGet("/", async (Guid orgId, Guid projectId, AppDbContext db) =>
            await db.Environments.AsNoTracking()
                .Where(e => e.ProjectId == projectId && e.Project!.OrganizationId == orgId)
                .OrderBy(e => e.Key).Select(e => ToResponse(e)).ToListAsync());

        g.MapDelete("/{envId:guid}", async (Guid orgId, Guid projectId, Guid envId, AppDbContext db, EvaluationCache cache) =>
        {
            var deleted = await db.Environments
                .Where(e => e.Id == envId && e.ProjectId == projectId && e.Project!.OrganizationId == orgId)
                .ExecuteDeleteAsync();
            if (deleted > 0) await cache.InvalidateOrganizationAsync(orgId);
            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        }).RequireAuthorization(Policies.Admin);

        return project;
    }

    private static EnvironmentResponse ToResponse(Environment e) => new(e.Id, e.ProjectId, e.Key, e.Name, e.CreatedAt);
}
