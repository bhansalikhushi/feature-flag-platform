using System.Text.Json;
using FeatureFlags.Api.Observability;
using StackExchange.Redis;

namespace FeatureFlags.Api.Caching;

/// <summary>
/// Caches what evaluation needs (flag configuration and API key scopes) in Redis. Each organization has a version token that is part of every
/// cache key; replacing the token makes all of that organization's entries unreachable at once.
/// Redis being unavailable never fails a request: reads fall through to the database.
/// </summary>
public class EvaluationCache(IConnectionMultiplexer redis, ILogger<EvaluationCache> logger, Telemetry telemetry)
{
    /// <summary>Upper bound on staleness if an invalidation is ever lost.</summary>
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);

    // Version tokens expire too: ids arrive in unauthenticated API keys, so they must not pile up forever.
    private static readonly TimeSpan VersionTtl = TimeSpan.FromHours(1);

    private static string VersionKey(Guid orgId) => $"ff:v1:version:{orgId}";

    /// <summary>Returns the cached value, or loads and caches it. A null load (not found) is not cached.</summary>
    public async Task<T?> GetOrLoadAsync<T>(Guid orgId, string entry, Func<Task<T?>> load) where T : class
    {
        string? key = null;
        var kind = entry[..entry.IndexOf(':')];
        try
        {
            var db = redis.GetDatabase();
            // The version is read BEFORE the database. If a write lands in between, whatever we store
            // goes under the old version and is never read again.
            var version = await db.StringGetAsync(VersionKey(orgId));
            if (version.IsNull)
            {
                await db.StringSetAsync(VersionKey(orgId), Guid.NewGuid().ToString("N"), VersionTtl, When.NotExists);
                version = await db.StringGetAsync(VersionKey(orgId));
            }
            key = $"ff:v1:{orgId}:{version}:{entry}";

            var cached = await db.StringGetAsync(key);
            if (!cached.IsNull)
            {
                telemetry.CacheLookup(kind, "hit");
                return JsonSerializer.Deserialize<T>(cached.ToString());
            }
            telemetry.CacheLookup(kind, "miss");
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            telemetry.CacheLookup(kind, "error");
            logger.LogWarning(ex, "Redis read failed; evaluating from the database.");
        }

        var value = await load();
        if (value is null || key is null) return value;

        try
        {
            await redis.GetDatabase().StringSetAsync(key, JsonSerializer.Serialize(value), Ttl);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning(ex, "Redis write failed; result was not cached.");
        }
        return value;
    }

    /// <summary>Call after the database change has been committed.</summary>
    public async Task InvalidateOrganizationAsync(Guid orgId)
    {
        try
        {
            // A fresh random token rather than a counter: if Redis evicts the key, an old version can't come back.
            await redis.GetDatabase().StringSetAsync(VersionKey(orgId), Guid.NewGuid().ToString("N"), VersionTtl);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            // The database write already succeeded, so don't fail the request.
            logger.LogError(ex, "Cache invalidation failed for organization {OrganizationId}; entries may be stale for up to {Ttl}.", orgId, Ttl);
        }
    }
}
