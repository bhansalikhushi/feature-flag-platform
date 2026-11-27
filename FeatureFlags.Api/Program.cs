using FeatureFlags.Api;
using FeatureFlags.Api.Auth;
using FeatureFlags.Api.Caching;
using FeatureFlags.Api.Data;
using FeatureFlags.Api.Endpoints;
using FeatureFlags.Api.Observability;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

builder.AddAppObservability();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Default")));
builder.Services.AddSingleton<IConnectionMultiplexer>(sp => RedisConnection.Connect(
    sp.GetRequiredService<IConfiguration>().GetConnectionString("Redis")
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is not configured.")));
builder.Services.AddSingleton<EvaluationCache>();
builder.AddAppAuth();
builder.AddAppRateLimiting();
builder.Services.AddExceptionHandler<ConflictExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

var app = builder.Build();

// For single-instance setups such as docker compose. EF takes a database lock while migrating.
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.UseRequestLogging();
app.UseExceptionHandler();
app.UseAuthentication();
// Between the two: callers are identified, and rejected credentials still count against the limit.
app.UseRateLimiter();
app.UseAuthorization();

// Liveness: the process is up. Readiness: it can reach what it needs to serve requests.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();

app.MapGroup("/v1/auth").MapAuth().RequireRateLimiting(RateLimiting.Auth);
app.MapGroup("/v1/organizations").MapOrganizations();
app.MapGroup("/v1/flags").MapEvaluation().RequireAuthorization(Policies.Evaluate)
    .RequireRateLimiting(RateLimiting.Evaluation);

app.Run();

// Needed so the integration tests can reference the entry point.
public partial class Program;
