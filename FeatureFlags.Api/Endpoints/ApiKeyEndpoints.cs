using FeatureFlags.Api.Auth;
using FeatureFlags.Api.Caching;
using FeatureFlags.Api.Data;
using FeatureFlags.Core.Entities;
using FeatureFlags.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace FeatureFlags.Api.Endpoints;

public record CreateApiKeyRequest(string Name);
public record ApiKeyResponse(Guid Id, string Name, string Hint, DateTime CreatedAt, DateTime? RevokedAt);
/// <summary>The only time the full key is ever returned.</summary>
public record CreatedApiKeyResponse(Guid Id, string Name, string Key);

public static class ApiKeyEndpoints
{
    public static RouteGroupBuilder MapApiKeys(this RouteGroupBuilder project)
    {
        var g = project.MapGroup("/environments/{envId:guid}/api-keys").RequireAuthorization(Policies.Admin);

        g.MapPost("/", async (Guid orgId, Guid projectId, Guid envId, CreateApiKeyRequest req, AppDbContext db) =>
        {
            if (!Validation.IsValidName(req.Name))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required (max 200 chars)."] });
            if (!await EnvironmentExists(db, orgId, projectId, envId)) return Results.NotFound();

            var token = ApiKeyToken.Generate(orgId);
            var key = new ApiKey { EnvironmentId = envId, Name = req.Name.Trim(), Hash = ApiKeyToken.Hash(token), Hint = token[^4..] };
            db.ApiKeys.Add(key);
            await db.SaveChangesAsync();
            return Results.Created($"/v1/organizations/{orgId}/projects/{projectId}/environments/{envId}/api-keys/{key.Id}",
                new CreatedApiKeyResponse(key.Id, key.Name, token));
        });

        g.MapGet("/", async (Guid orgId, Guid projectId, Guid envId, AppDbContext db) =>
        {
            if (!await EnvironmentExists(db, orgId, projectId, envId)) return Results.NotFound();
            return Results.Ok(await db.ApiKeys.AsNoTracking().Where(k => k.EnvironmentId == envId).OrderBy(k => k.CreatedAt)
                .Select(k => new ApiKeyResponse(k.Id, k.Name, k.Hint, k.CreatedAt, k.RevokedAt)).ToListAsync());
        });

        // Revoking keeps the row, so there is a record that the key existed.
        g.MapDelete("/{keyId:guid}", async (Guid orgId, Guid projectId, Guid envId, Guid keyId, AppDbContext db, EvaluationCache cache) =>
        {
            var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Id == keyId && k.EnvironmentId == envId && k.RevokedAt == null
                && k.Environment!.ProjectId == projectId && k.Environment.Project!.OrganizationId == orgId);
            if (key is null) return Results.NotFound();
            key.RevokedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            await cache.InvalidateOrganizationAsync(orgId);
            return Results.NoContent();
        });

        return project;
    }

    private static Task<bool> EnvironmentExists(AppDbContext db, Guid orgId, Guid projectId, Guid envId) =>
        db.Environments.AnyAsync(e => e.Id == envId && e.ProjectId == projectId && e.Project!.OrganizationId == orgId);
}
