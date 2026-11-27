using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using FeatureFlags.Api.Caching;
using FeatureFlags.Api.Data;
using FeatureFlags.Api.Endpoints;
using FeatureFlags.Core.Evaluation;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace FeatureFlags.Tests.Integration;

[Collection("api")]
public class CacheTests(ApiFixture api)
{
    private readonly HttpClient _client = api.CreateClient();

    private record Seeded(Guid Org, Guid Project, Guid Environment)
    {
        public string OrgUrl => $"/v1/organizations/{Org}";
        public string ProjectUrl => $"{OrgUrl}/projects/{Project}";
        public string StateUrl => $"{ProjectUrl}/flags/beta/environments/prod";
        public string EvalUrl => $"/v1/flags/evaluate?org={Org}&project=web&environment=prod&flag=beta&userId=u1&country=US";
    }

    private async Task<T> Post<T>(string url, object body)
    {
        var res = await _client.PostAsJsonAsync(url, body);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<T>())!;
    }

    /// <summary>An enabled flag targeting US users.</summary>
    private async Task<Seeded> Seed()
    {
        var org = await api.RegisterAsync(_client, "Cache Co");
        var project = await Post<ProjectResponse>($"/v1/organizations/{org.Id}/projects", new CreateProjectRequest("web", "Web"));
        var url = $"/v1/organizations/{org.Id}/projects/{project.Id}";
        var env = await Post<EnvironmentResponse>($"{url}/environments", new CreateEnvironmentRequest("prod", "Production"));
        await Post<FlagResponse>($"{url}/flags", new CreateFlagRequest("beta", "Beta", null));

        var seeded = new Seeded(org.Id, project.Id, env.Id);
        List<RuleDto> rules = [new([new("country", ConditionOperator.In, ["US"])])];
        (await _client.PutAsJsonAsync(seeded.StateUrl, new SetFlagStateRequest(true, rules))).EnsureSuccessStatusCode();
        return seeded;
    }

    private async Task<EvaluationResponse> Evaluate(Seeded s, HttpClient? client = null) =>
        (await (client ?? _client).GetFromJsonAsync<EvaluationResponse>(s.EvalUrl))!;

    // Changes the database behind the API's back, so no invalidation happens.
    private async Task DisableDirectly(Seeded s)
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var updated = await db.FlagStates.Where(x => x.EnvironmentId == s.Environment)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.Enabled, false));
        Assert.Equal(1, updated);
    }

    [Fact]
    public async Task Evaluation_is_served_from_cache_including_rules()
    {
        var s = await Seed();
        Assert.Equal("RuleMatch", (await Evaluate(s)).Reason);
        await DisableDirectly(s);
        // Still the cached answer: proves the database wasn't consulted.
        Assert.Equal("RuleMatch", (await Evaluate(s)).Reason);
    }

    [Fact]
    public async Task Changing_flag_state_is_visible_immediately()
    {
        var s = await Seed();
        Assert.True((await Evaluate(s)).Value);

        (await _client.PutAsJsonAsync(s.StateUrl, new SetFlagStateRequest(false))).EnsureSuccessStatusCode();
        Assert.Equal("Disabled", (await Evaluate(s)).Reason);

        (await _client.PutAsJsonAsync(s.StateUrl, new SetFlagStateRequest(true, [], 0))).EnsureSuccessStatusCode();
        Assert.Equal("RolloutExcluded", (await Evaluate(s)).Reason);
    }

    [Theory]
    [InlineData("flag")]
    [InlineData("environment")]
    [InlineData("project")]
    [InlineData("organization")]
    public async Task Deleting_anything_above_a_cached_flag_invalidates_it(string what)
    {
        var s = await Seed();
        Assert.True((await Evaluate(s)).Value);

        var url = what switch
        {
            "flag" => $"{s.ProjectUrl}/flags/beta",
            "environment" => $"{s.ProjectUrl}/environments/{s.Environment}",
            "project" => s.ProjectUrl,
            _ => s.OrgUrl,
        };
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(s.EvalUrl)).StatusCode);
    }

    [Fact]
    public async Task Evaluation_and_writes_keep_working_when_Redis_is_down()
    {
        var s = await Seed();
        // Nothing listens on port 1.
        await using var dead = RedisConnection.Connect("localhost:1,connectTimeout=200,connectRetry=1");
        using var app = api.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.AddSingleton<IConnectionMultiplexer>(dead)));
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = _client.DefaultRequestHeaders.Authorization;

        Assert.True((await Evaluate(s, client)).Value); // warm up the new server before timing
        var timer = Stopwatch.StartNew();
        (await client.PutAsJsonAsync(s.StateUrl, new SetFlagStateRequest(false))).EnsureSuccessStatusCode();
        Assert.False((await Evaluate(s, client)).Value);
        // Failing fast, not waiting out Redis's default 5 s timeout on each command.
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(4), $"Took {timer.Elapsed} with Redis down.");
    }
}
