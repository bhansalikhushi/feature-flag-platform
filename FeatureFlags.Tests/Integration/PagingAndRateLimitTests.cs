using System.Net;
using System.Net.Http.Json;
using FeatureFlags.Api;
using FeatureFlags.Api.Endpoints;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace FeatureFlags.Tests.Integration;

[Collection("api")]
public class PagingAndRateLimitTests(ApiFixture api)
{
    private readonly HttpClient _admin = api.CreateClient();

    private async Task<string> ProjectsUrl() => $"/v1/organizations/{(await api.RegisterAsync(_admin)).Id}/projects";

    [Fact]
    public async Task Lists_are_paged_in_a_stable_order()
    {
        var url = await ProjectsUrl();
        foreach (var key in new[] { "c", "a", "e", "b", "d" })
            (await _admin.PostAsJsonAsync(url, new CreateProjectRequest(key, key))).EnsureSuccessStatusCode();

        async Task<Paged<ProjectResponse>> Page(int n) =>
            (await _admin.GetFromJsonAsync<Paged<ProjectResponse>>($"{url}?page={n}&pageSize=2"))!;

        var first = await Page(1);
        Assert.Equal(5, first.Total);
        Assert.Equal(["a", "b"], first.Items.Select(p => p.Key));
        Assert.Equal(["e"], (await Page(3)).Items.Select(p => p.Key));
        Assert.Empty((await Page(4)).Items);

        var defaults = (await _admin.GetFromJsonAsync<Paged<ProjectResponse>>(url))!;
        Assert.Equal((1, 50), (defaults.Page, defaults.PageSize));
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("page=2147483647")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    public async Task Out_of_range_paging_is_rejected(string query)
    {
        var url = await ProjectsUrl();
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.GetAsync($"{url}?{query}")).StatusCode);
    }

    private HttpClient LimitedClient(Action<RateLimitSettings> limits) =>
        api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.Configure(limits))).CreateClient();

    [Fact]
    public async Task Repeated_logins_are_throttled()
    {
        var client = LimitedClient(l => l.AuthPerMinute = 3);
        var attempt = new LoginRequest("nobody@example.com", "wrong-password-here");
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/v1/auth/login", attempt)).StatusCode);

        var blocked = await client.PostAsJsonAsync("/v1/auth/login", attempt);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.NotNull(blocked.Headers.RetryAfter);
    }

    [Fact]
    public async Task Each_api_key_has_its_own_evaluation_limit()
    {
        var url = await ProjectsUrl();
        var project = (await (await _admin.PostAsJsonAsync(url, new CreateProjectRequest("web", "Web")))
            .Content.ReadFromJsonAsync<ProjectResponse>())!;
        var envs = $"{url}/{project.Id}/environments";
        var env = (await (await _admin.PostAsJsonAsync(envs, new CreateEnvironmentRequest("prod", "Prod")))
            .Content.ReadFromJsonAsync<EnvironmentResponse>())!;
        var keys = new[]
        {
            await api.ApiKeyClientAsync(_admin, $"{envs}/{env.Id}"),
            await api.ApiKeyClientAsync(_admin, $"{envs}/{env.Id}"),
        };

        var limited = api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.Configure<RateLimitSettings>(l =>
        {
            l.EvaluationBurst = 2;
            l.EvaluationPerSecond = 1;
        })));
        HttpClient Client(HttpClient source)
        {
            var client = limited.CreateClient();
            client.DefaultRequestHeaders.Add("X-Api-Key", source.DefaultRequestHeaders.GetValues("X-Api-Key"));
            return client;
        }
        var (a, b) = (Client(keys[0]), Client(keys[1]));

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 6; i++) statuses.Add((await a.GetAsync("/v1/flags/evaluate?flag=x")).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
        // The other key is unaffected (404: there is no flag "x").
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync("/v1/flags/evaluate?flag=x")).StatusCode);
    }
}
