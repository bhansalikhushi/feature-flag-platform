using FeatureFlags.Api.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FeatureFlags.Api.Observability;

/// <summary>Readiness depends on PostgreSQL only: the API works without Redis, just slower.</summary>
public class DatabaseHealthCheck(AppDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        await db.Database.CanConnectAsync(ct)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Cannot connect to PostgreSQL.");
}
