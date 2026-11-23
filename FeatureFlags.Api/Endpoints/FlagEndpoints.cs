using FeatureFlags.Api.Data;
using FeatureFlags.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FeatureFlags.Api.Endpoints;

public record CreateFlagRequest(string Key, string Name, string? Description);
public record UpdateFlagRequest(string Name, string? Description);
public record SetFlagStateRequest(bool Enabled);
public record FlagEnvironmentState(string EnvironmentKey, bool Enabled, DateTime UpdatedAt);
public record FlagResponse(Guid Id, Guid ProjectId, string Key, string Name, string? Description,
    DateTime CreatedAt, IReadOnlyList<FlagEnvironmentState> States);

public static class FlagEndpoints
{
    public static RouteGroupBuilder MapFlags(this RouteGroupBuilder project)
    {
        var g = project.MapGroup("/flags");

        g.MapPost("/", async (Guid orgId, Guid projectId, CreateFlagRequest req, AppDbContext db) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (!Validation.IsValidKey(req.Key)) errors["key"] = ["Key must be lowercase letters, digits and hyphens."];
            if (!Validation.IsValidName(req.Name)) errors["name"] = ["Name is required (max 200 chars)."];
            if (req.Description is { Length: > 1000 }) errors["description"] = ["Description is max 1000 chars."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            if (!await db.Projects.AnyAsync(p => p.Id == projectId && p.OrganizationId == orgId)) return Results.NotFound();

            var flag = new Flag { ProjectId = projectId, Key = req.Key, Name = req.Name.Trim(), Description = req.Description };
            db.Flags.Add(flag);
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Results.Conflict(new { error = $"Flag key '{req.Key}' already exists in this project." });
            }
            return Results.Created($"/v1/organizations/{orgId}/projects/{projectId}/flags/{flag.Key}", ToResponse(flag));
        });

        g.MapGet("/", async (Guid orgId, Guid projectId, AppDbContext db) =>
        {
            var flags = await Scoped(db, orgId, projectId).AsNoTracking().OrderBy(f => f.Key).ToListAsync();
            return flags.Select(ToResponse).ToList();
        });

        g.MapGet("/{flagKey}", async (Guid orgId, Guid projectId, string flagKey, AppDbContext db) =>
            await Scoped(db, orgId, projectId).AsNoTracking().FirstOrDefaultAsync(f => f.Key == flagKey) is { } f
                ? Results.Ok(ToResponse(f))
                : Results.NotFound());

        g.MapPut("/{flagKey}", async (Guid orgId, Guid projectId, string flagKey, UpdateFlagRequest req, AppDbContext db) =>
        {
            if (!Validation.IsValidName(req.Name))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required (max 200 chars)."] });

            var f = await Scoped(db, orgId, projectId).FirstOrDefaultAsync(x => x.Key == flagKey);
            if (f is null) return Results.NotFound();
            f.Name = req.Name.Trim();
            f.Description = req.Description;
            await db.SaveChangesAsync();
            return Results.Ok(ToResponse(f));
        });

        g.MapDelete("/{flagKey}", async (Guid orgId, Guid projectId, string flagKey, AppDbContext db) =>
        {
            var deleted = await db.Flags
                .Where(f => f.Key == flagKey && f.ProjectId == projectId && f.Project!.OrganizationId == orgId)
                .ExecuteDeleteAsync();
            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        });

        // Turn a flag on or off in one environment. A missing state row means "off".
        g.MapPut("/{flagKey}/environments/{envKey}", async (Guid orgId, Guid projectId, string flagKey, string envKey,
            SetFlagStateRequest req, AppDbContext db) =>
        {
            var flag = await Scoped(db, orgId, projectId).FirstOrDefaultAsync(f => f.Key == flagKey);
            var env = await db.Environments.FirstOrDefaultAsync(e => e.ProjectId == projectId && e.Key == envKey
                && e.Project!.OrganizationId == orgId);
            if (flag is null || env is null) return Results.NotFound();

            var state = flag.States.FirstOrDefault(s => s.EnvironmentId == env.Id);
            if (state is null)
            {
                state = new FlagState { FlagId = flag.Id, EnvironmentId = env.Id };
                db.FlagStates.Add(state);
            }
            state.Enabled = req.Enabled;
            state.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(new FlagEnvironmentState(env.Key, state.Enabled, state.UpdatedAt));
        });

        return project;
    }

    // Every flag query goes through here so it can never cross the tenant boundary.
    private static IQueryable<Flag> Scoped(AppDbContext db, Guid orgId, Guid projectId) =>
        db.Flags.Include(f => f.States).ThenInclude(s => s.Environment)
            .Where(f => f.ProjectId == projectId && f.Project!.OrganizationId == orgId);

    private static FlagResponse ToResponse(Flag f) => new(f.Id, f.ProjectId, f.Key, f.Name, f.Description, f.CreatedAt,
        f.States.Where(s => s.Environment != null)
            .Select(s => new FlagEnvironmentState(s.Environment!.Key, s.Enabled, s.UpdatedAt))
            .OrderBy(s => s.EnvironmentKey).ToList());
}
