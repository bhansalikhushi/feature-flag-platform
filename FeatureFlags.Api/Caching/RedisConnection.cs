using StackExchange.Redis;

namespace FeatureFlags.Api.Caching;

public static class RedisConnection
{
    // Redis is only a cache: start without it, and fail fast instead of queueing while it's away.
    public static IConnectionMultiplexer Connect(string connectionString)
    {
        var options = ConfigurationOptions.Parse(connectionString);
        options.AbortOnConnectFail = false;
        options.BacklogPolicy = BacklogPolicy.FailFast;
        options.AsyncTimeout = 500;
        return ConnectionMultiplexer.Connect(options);
    }
}
