using FeatureFlags.Api.Data;
using FeatureFlags.Api.Endpoints;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Default")));
builder.Services.AddOpenApi();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapGroup("/v1/organizations").MapOrganizations();
app.MapGroup("/v1/flags").MapEvaluation();

app.Run();

// Needed so the integration tests can reference the entry point.
public partial class Program;
