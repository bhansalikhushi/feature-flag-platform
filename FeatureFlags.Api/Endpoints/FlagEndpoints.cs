using FeatureFlags.Api.Auditing;
using System.Security.Claims;
using System.Text.Json.Serialization;
using FeatureFlags.Api.Auth;
using FeatureFlags.Api.Caching;
using FeatureFlags.Api.Data;
using FeatureFlags.Core.Entities;
using FeatureFlags.Core.Evaluation;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FeatureFlags.Api.Endpoints;

public record CreateFlagRequest(string Key, string Name, string? Description);
public record UpdateFlagRequest(string Name, string? Description);
public record ConditionDto(string Attribute,
    [property: JsonConverter(typeof(JsonStringEnumConverter<ConditionOperator>))] ConditionOperator Operator, List<string> Values);
public record RuleDto(List<ConditionDto> Conditions);
/// <summary>
/// Rules or RolloutPercentage omitted (null) leaves the existing value untouched; an empty rule list clears the rules.
/// </summary>
public record SetFlagStateRequest(bool Enabled, List<RuleDto>? Rules = null, int? RolloutPercentage = null);
public record FlagEnvironmentState(string EnvironmentKey, bool Enabled, DateTime UpdatedAt,
    IReadOnlyList<RuleDto> Rules, int RolloutPercentage);
public record FlagResponse(Guid Id, Guid ProjectId, string Key, string Name, string? Description,
    DateTime CreatedAt, IReadOnlyList<FlagEnvironmentState> States);

public static class FlagEndpoints
{
    public static RouteGroupBuilder MapFlags(this RouteGroupBuilder project)
    {
        var g = project.MapGroup("/flags");

        g.MapPost("/", async (Guid orgId, Guid projectId, CreateFlagRequest req, AppDbContext db, ClaimsPrincipal actor) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (!Validation.IsValidKey(req.Key)) errors["key"] = ["Key must be lowercase letters, digits and hyphens."];
            if (!Validation.IsValidName(req.Name)) errors["name"] = ["Name is required (max 200 chars)."];
            if (req.Description is { Length: > 1000 }) errors["description"] = ["Description is max 1000 chars."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            if (!await db.Projects.AnyAsync(p => p.Id == projectId && p.OrganizationId == orgId)) return Results.NotFound();

            var flag = new Flag { ProjectId = projectId, Key = req.Key, Name = req.Name.Trim(), Description = req.Description };
            db.Flags.Add(flag);
            db.Record(actor, orgId, "flag.created", flag.Id, flag.Key, after: new { flag.Name, flag.Description });
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Results.Conflict(new { error = $"Flag key '{req.Key}' already exists in this project." });
            }
            return Results.Created($"/v1/organizations/{orgId}/projects/{projectId}/flags/{flag.Key}", ToResponse(flag));
        }).RequireAuthorization(Policies.Editor);

        g.MapGet("/", (Guid orgId, Guid projectId, [AsParameters] PageQuery paging, AppDbContext db) =>
            paging.ApplyAsync(Scoped(db, orgId, projectId).AsNoTracking().OrderBy(f => f.Key), ToResponse));

        g.MapGet("/{flagKey}", async (Guid orgId, Guid projectId, string flagKey, AppDbContext db) =>
            await Scoped(db, orgId, projectId).AsNoTracking().FirstOrDefaultAsync(f => f.Key == flagKey) is { } f
                ? Results.Ok(ToResponse(f))
                : Results.NotFound());

        g.MapPut("/{flagKey}", async (Guid orgId, Guid projectId, string flagKey, UpdateFlagRequest req, AppDbContext db, ClaimsPrincipal actor) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (!Validation.IsValidName(req.Name)) errors["name"] = ["Name is required (max 200 chars)."];
            if (req.Description is { Length: > 1000 }) errors["description"] = ["Description is max 1000 chars."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var f = await Scoped(db, orgId, projectId).FirstOrDefaultAsync(x => x.Key == flagKey);
            if (f is null) return Results.NotFound();
            db.Record(actor, orgId, "flag.updated", f.Id, f.Key,
                new { f.Name, f.Description }, new { Name = req.Name.Trim(), req.Description });
            f.Name = req.Name.Trim();
            f.Description = req.Description;
            await db.SaveChangesAsync();
            return Results.Ok(ToResponse(f));
        }).RequireAuthorization(Policies.Editor);

        g.MapDelete("/{flagKey}", async (Guid orgId, Guid projectId, string flagKey, AppDbContext db, EvaluationCache cache,
            ClaimsPrincipal actor) =>
        {
            var f = await db.Flags
                .FirstOrDefaultAsync(x => x.Key == flagKey && x.ProjectId == projectId && x.Project!.OrganizationId == orgId);
            if (f is null) return Results.NotFound();
            db.Flags.Remove(f);
            db.Record(actor, orgId, "flag.deleted", f.Id, f.Key, before: new { f.Name, f.Description });
            await db.SaveChangesAsync();
            await cache.InvalidateOrganizationAsync(orgId);
            return Results.NoContent();
        }).RequireAuthorization(Policies.Admin);

        // Turn a flag on or off in one environment. A missing state row means "off".
        g.MapPut("/{flagKey}/environments/{envKey}", async (Guid orgId, Guid projectId, string flagKey, string envKey,
            SetFlagStateRequest req, AppDbContext db, EvaluationCache cache, ClaimsPrincipal actor) =>
        {
            if (req.Rules is not null && ValidateRules(req.Rules) is { Count: > 0 } ruleErrors)
                return Results.ValidationProblem(ruleErrors);
            if (req.RolloutPercentage is < 0 or > 100)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["rolloutPercentage"] = ["Must be between 0 and 100."] });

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
            // A missing row behaves as off at 100%, which is what a new FlagState holds.
            var before = Snapshot(state);
            state.Enabled = req.Enabled;
            if (req.Rules is not null) state.Rules = req.Rules.Select(ToRule).ToList();
            if (req.RolloutPercentage is { } percentage) state.RolloutPercentage = percentage;
            state.UpdatedAt = DateTime.UtcNow;
            db.Record(actor, orgId, "flag.state_changed", flag.Id, flag.Key, before, Snapshot(state), env.Key);
            await db.SaveChangesAsync();
            await cache.InvalidateOrganizationAsync(orgId);
            return Results.Ok(new FlagEnvironmentState(env.Key, state.Enabled, state.UpdatedAt, (state.Rules ?? []).Select(ToDto).ToList(),
                state.RolloutPercentage));
        }).RequireAuthorization(Policies.Editor);

        return project;
    }

    private static object Snapshot(FlagState s) =>
        new { s.Enabled, Rules = (s.Rules ?? []).Select(ToDto).ToList(), s.RolloutPercentage };

    private static Dictionary<string, string[]> ValidateRules(List<RuleDto> rules)
    {
        var errors = new Dictionary<string, string[]>();
        if (rules.Count > 50) errors["rules"] = ["At most 50 rules."];
        for (var i = 0; i < rules.Count; i++)
        {
            var conds = rules[i].Conditions;
            if (conds is not { Count: > 0 and <= 20 })
            {
                errors[$"rules[{i}]"] = ["A rule needs 1 to 20 conditions."];
                continue;
            }
            for (var j = 0; j < conds.Count; j++)
            {
                var c = conds[j];
                var key = $"rules[{i}].conditions[{j}]";
                if (c.Attribute is null || !FlagEvaluator.SupportedAttributes.Contains(c.Attribute))
                    errors[key] = [$"Attribute must be one of: {string.Join(", ", FlagEvaluator.SupportedAttributes.Order())}."];
                else if (!Enum.IsDefined(c.Operator))
                    errors[key] = ["Unknown operator."];
                else if (c.Values is not { Count: > 0 and <= 100 } || c.Values.Any(string.IsNullOrWhiteSpace))
                    errors[key] = ["Values must contain 1 to 100 non-empty strings."];
            }
        }
        return errors;
    }

    private static TargetingRule ToRule(RuleDto r) => new()
    {
        Conditions = r.Conditions.Select(c => new Condition
        {
            Attribute = c.Attribute.ToLowerInvariant(),
            Operator = c.Operator,
            Values = c.Values.Select(v => v.Trim()).ToList(),
        }).ToList(),
    };

    private static RuleDto ToDto(TargetingRule r) =>
        new(r.Conditions.Select(c => new ConditionDto(c.Attribute, c.Operator, c.Values)).ToList());

    // Every flag query goes through here so it can never cross the tenant boundary.
    private static IQueryable<Flag> Scoped(AppDbContext db, Guid orgId, Guid projectId) =>
        db.Flags.Include(f => f.States).ThenInclude(s => s.Environment)
            .Where(f => f.ProjectId == projectId && f.Project!.OrganizationId == orgId);

    private static FlagResponse ToResponse(Flag f) => new(f.Id, f.ProjectId, f.Key, f.Name, f.Description, f.CreatedAt,
        f.States.Where(s => s.Environment != null)
            .Select(s => new FlagEnvironmentState(s.Environment!.Key, s.Enabled, s.UpdatedAt, (s.Rules ?? []).Select(ToDto).ToList(),
                s.RolloutPercentage))
            .OrderBy(s => s.EnvironmentKey).ToList());
}
