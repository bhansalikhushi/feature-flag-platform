using FeatureFlags.Api.Caching;
using FeatureFlags.Api.Data;
using FeatureFlags.Core.Evaluation;
using Microsoft.EntityFrameworkCore;

namespace FeatureFlags.Api.Endpoints;

public record EvaluationResponse(string Flag, string Environment, bool Value, string Reason, int? MatchedRuleIndex);

public static class EvaluationEndpoints
{
    public static RouteGroupBuilder MapEvaluation(this RouteGroupBuilder g)
    {
        // GET /v1/flags/evaluate?org=<id>&project=web&environment=prod&flag=new-ui&userId=u1&country=US&plan=pro&role=admin
        // The org/project/environment trio identifies the tenant until API keys arrive (Day 4).
        g.MapGet("/evaluate", async (Guid? org, string? project, string? environment, string? flag,
            string? userId, string? country, string? plan, string? role, AppDbContext db, EvaluationCache cache) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (org is null) errors["org"] = ["org is required."];
            if (string.IsNullOrWhiteSpace(project)) errors["project"] = ["project is required."];
            if (string.IsNullOrWhiteSpace(environment)) errors["environment"] = ["environment is required."];
            if (string.IsNullOrWhiteSpace(flag)) errors["flag"] = ["flag is required."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var config = await cache.GetOrLoadAsync(org!.Value, project!, environment!, flag!,
                () => LoadConfig(db, org.Value, project!, environment!, flag!));
            if (config is null) return Results.NotFound();

            var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (country is not null) attrs["country"] = country;
            if (plan is not null) attrs["plan"] = plan;
            if (role is not null) attrs["role"] = role;

            var result = FlagEvaluator.Evaluate(flag!, config.Enabled, config.Rules, config.RolloutPercentage,
                new EvaluationContext { UserId = userId, Attributes = attrs });

            return Results.Ok(new EvaluationResponse(flag!, environment!, result.Value, result.Reason.ToString(), result.MatchedRuleIndex));
        });

        return g;
    }

    /// <summary>Null when the flag or environment doesn't exist in this organization.</summary>
    private static async Task<FlagConfig?> LoadConfig(AppDbContext db, Guid org, string project, string environment, string flag)
    {
        var found = await db.Flags.AsNoTracking()
            .Where(f => f.Key == flag && f.Project!.Key == project && f.Project.OrganizationId == org)
            .Select(f => new { f.Id, f.ProjectId })
            .FirstOrDefaultAsync();
        if (found is null) return null;

        var env = await db.Environments.AsNoTracking()
            .FirstOrDefaultAsync(e => e.ProjectId == found.ProjectId && e.Key == environment);
        if (env is null) return null;

        // No state row means the flag has never been turned on here: off.
        var state = await db.FlagStates.AsNoTracking()
            .FirstOrDefaultAsync(s => s.FlagId == found.Id && s.EnvironmentId == env.Id);
        return state is null ? FlagConfig.Off : new FlagConfig(state.Enabled, state.Rules ?? [], state.RolloutPercentage);
    }
}
