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
builder.Services.AddOpenApi();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapGroup("/v1/auth").MapAuth();
app.MapGroup("/v1/organizations").MapOrganizations();
// Open until API keys land.
app.MapGroup("/v1/flags").MapEvaluation().AllowAnonymous();

app.Run();

// Needed so the integration tests can reference the entry point.
public partial class Program;
