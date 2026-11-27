using System.Net.Http.Headers;
using System.Net.Http.Json;
using FeatureFlags.Api.Data;
using FeatureFlags.Api.Endpoints;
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
        UseSetting("Jwt:SigningKey", "integration-test-signing-key-0123456789");
        // Effectively unlimited; RateLimitTests lowers them on its own server.
        foreach (var limit in new[] { "AuthPerMinute", "ManagementPerMinute", "EvaluationPerSecond", "EvaluationBurst" })
            UseSetting($"RateLimits:{limit}", "1000000");
        UseSetting("ConnectionStrings:Redis", _redis.GetConnectionString());
        UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }

    public const string Password = "correct-horse-battery";

    public static string NewEmail() => $"user-{Guid.NewGuid():N}@example.com";

    /// <summary>Registers a new organization and signs the client in as its admin.</summary>
    public async Task<OrganizationResponse> RegisterAsync(HttpClient client, string name = "Acme")
    {
        var res = await client.PostAsJsonAsync("/v1/auth/register", new RegisterRequest(name, NewEmail(), Password));
        res.EnsureSuccessStatusCode();
        var token = (await res.Content.ReadFromJsonAsync<TokenResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        return (await client.GetFromJsonAsync<OrganizationResponse>($"/v1/organizations/{token.OrganizationId}"))!;
    }

    /// <summary>A client that authenticates with a fresh API key for the given environment.</summary>
    public async Task<HttpClient> ApiKeyClientAsync(HttpClient admin, string environmentUrl)
    {
        var res = await admin.PostAsJsonAsync($"{environmentUrl}/api-keys", new CreateApiKeyRequest("test"));
        res.EnsureSuccessStatusCode();
        var key = (await res.Content.ReadFromJsonAsync<CreatedApiKeyResponse>())!.Key;
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", key);
        return client;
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
