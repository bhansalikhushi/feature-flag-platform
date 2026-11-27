using FeatureFlags.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;
using Xunit;

namespace FeatureFlags.Tests.Integration;

/// <summary>Starts throwaway PostgreSQL and Redis containers and a test server wired to it. Shared by all tests in the collection.</summary>
public class ApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16").Build();

    private readonly RedisContainer _redis = new RedisBuilder("redis:7").Build();

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _redis.StartAsync());
        UseSetting("ConnectionStrings:Redis", _redis.GetConnectionString());
        UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
        await _redis.DisposeAsync();
    }

    private void UseSetting(string key, string value) =>
        Environment.SetEnvironmentVariable(key.Replace(":", "__"), value);
}

[CollectionDefinition("api")]
public class ApiCollection : ICollectionFixture<ApiFixture>;
