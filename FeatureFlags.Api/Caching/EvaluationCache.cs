using System.Text.Json;
using FeatureFlags.Core.Evaluation;
using StackExchange.Redis;

namespace FeatureFlags.Api.Caching;

/// <summary>
/// Caches flag configuration in Redis. Each organization has a version token that is part of every
/// cache key; replacing the token makes all of that organization's entries unreachable at once.
/// Redis being unavailable never fails a request: reads fall through to the database.
/// </summary>
public class EvaluationCache(IConnectionMultiplexer redis, ILogger<EvaluationCache> logger)
{
    /// <summary>Upper bound on staleness if an invalidation is ever lost.</summary>
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);

    private static string VersionKey(Guid orgId) => $"ff:v1:version:{orgId}";

    /// <summary>Returns the cached config, or loads and caches it. A null load (not found) is not cached.</summary>
    public async Task<FlagConfig?> GetOrLoadAsync(Guid orgId, string project, string environment, string flag,
        Func<Task<FlagConfig?>> load)
    {
        string? key = null;
        try
        {
            var db = redis.GetDatabase();
            // The version is read BEFORE the database. If a write lands in between, whatever we store
            // goes under the old version and is never read again.
            var version = await db.StringGetAsync(VersionKey(orgId));
            if (version.IsNull)
            {
                await db.StringSetAsync(VersionKey(orgId), Guid.NewGuid().ToString("N"), when: When.NotExists);
                version = await db.StringGetAsync(VersionKey(orgId));
            }
            key = $"ff:v1:flag:{orgId}:{version}:{project}:{environment}:{flag}";

            var cached = await db.StringGetAsync(key);
            if (!cached.IsNull) return JsonSerializer.Deserialize<FlagConfig>(cached.ToString());
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning(ex, "Redis read failed; evaluating from the database.");
        }

        var config = await load();
        if (config is null || key is null) return config;

        try
        {
            await redis.GetDatabase().StringSetAsync(key, JsonSerializer.Serialize(config), Ttl);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning(ex, "Redis write failed; result was not cached.");
        }
        return config;
    }

    /// <summary>Call after the database change has been committed.</summary>
    public async Task InvalidateOrganizationAsync(Guid orgId)
    {
        try
        {
            // A fresh random token rather than a counter: if Redis evicts the key, an old version can't come back.
            await redis.GetDatabase().StringSetAsync(VersionKey(orgId), Guid.NewGuid().ToString("N"));
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            // The database write already succeeded, so don't fail the request.
            logger.LogError(ex, "Cache invalidation failed for organization {OrganizationId}; entries may be stale for up to {Ttl}.", orgId, Ttl);
        }
    }
}
