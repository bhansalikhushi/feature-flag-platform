using FeatureFlags.Api;
using FeatureFlags.Api.Auth;
using FeatureFlags.Api.Caching;
using FeatureFlags.Api.Data;
using FeatureFlags.Api.Endpoints;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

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

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.UseExceptionHandler();
app.UseAuthentication();
// Between the two: callers are identified, and rejected credentials still count against the limit.
app.UseRateLimiter();
app.UseAuthorization();

app.MapGroup("/v1/auth").MapAuth().RequireRateLimiting(RateLimiting.Auth);
app.MapGroup("/v1/organizations").MapOrganizations();
app.MapGroup("/v1/flags").MapEvaluation().RequireAuthorization(Policies.Evaluate)
    .RequireRateLimiting(RateLimiting.Evaluation);

app.Run();

// Needed so the integration tests can reference the entry point.
public partial class Program;
