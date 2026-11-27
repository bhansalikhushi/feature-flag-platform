using System.Net;
using System.Net.Http.Json;
using FeatureFlags.Api.Data;
using FeatureFlags.Api.Endpoints;
using FeatureFlags.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FeatureFlags.Tests.Integration;

[Collection("api")]
public class ApiKeyTests(ApiFixture api)
{
    private readonly HttpClient _admin = api.CreateClient();
    private const string EvalUrl = "/v1/flags/evaluate?flag=f";

    private async Task<(Guid Org, string EnvUrl)> Setup()
    {
        var org = await api.RegisterAsync(_admin);
        var projects = $"/v1/organizations/{org.Id}/projects";
        var project = (await (await _admin.PostAsJsonAsync(projects, new CreateProjectRequest("web", "Web")))
            .Content.ReadFromJsonAsync<ProjectResponse>())!;
        var env = (await (await _admin.PostAsJsonAsync($"{projects}/{project.Id}/environments", new CreateEnvironmentRequest("prod", "Prod")))
            .Content.ReadFromJsonAsync<EnvironmentResponse>())!;
        (await _admin.PostAsJsonAsync($"{projects}/{project.Id}/flags", new CreateFlagRequest("f", "F", null))).EnsureSuccessStatusCode();
        return (org.Id, $"{projects}/{project.Id}/environments/{env.Id}");
    }

    private async Task<CreatedApiKeyResponse> CreateKey(string envUrl) =>
        (await (await _admin.PostAsJsonAsync($"{envUrl}/api-keys", new CreateApiKeyRequest("app")))
            .Content.ReadFromJsonAsync<CreatedApiKeyResponse>())!;

    private async Task<HttpStatusCode> EvaluateWith(string? key)
    {
        var client = api.CreateClient();
        if (key is not null) client.DefaultRequestHeaders.Add("X-Api-Key", key);
        return (await client.GetAsync(EvalUrl)).StatusCode;
    }

    [Fact]
    public async Task Key_is_shown_once_and_only_its_hash_is_stored()
    {
        var (_, envUrl) = await Setup();
        var created = await CreateKey(envUrl);

        var listing = await _admin.GetStringAsync($"{envUrl}/api-keys");
        Assert.DoesNotContain(created.Key, listing);

        using var scope = api.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ApiKeys.SingleAsync(k => k.Id == created.Id);
        Assert.Equal(ApiKeyToken.Hash(created.Key), stored.Hash);
        Assert.Equal(created.Key[^4..], stored.Hint);
    }

    [Fact]
    public async Task Revoking_a_key_stops_it_working_even_when_cached()
    {
        var (_, envUrl) = await Setup();
        var created = await CreateKey(envUrl);
        Assert.Equal(HttpStatusCode.OK, await EvaluateWith(created.Key));

        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"{envUrl}/api-keys/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await EvaluateWith(created.Key));
    }

    [Fact]
    public async Task Missing_malformed_or_tampered_keys_are_unauthorized()
    {
        var (_, envUrl) = await Setup();
        var key = (await CreateKey(envUrl)).Key;
        var otherOrg = ApiKeyToken.Generate(Guid.NewGuid())[..37] + key[37..]; // right secret, wrong organization
        var wrongSecret = key[..37] + new string('A', 43);

        foreach (var bad in new[] { null, "nonsense", otherOrg, wrongSecret })
            Assert.Equal(HttpStatusCode.Unauthorized, await EvaluateWith(bad));
    }

    [Fact]
    public async Task User_tokens_cannot_evaluate_and_api_keys_cannot_manage()
    {
        var (org, envUrl) = await Setup();
        Assert.Equal(HttpStatusCode.Unauthorized, (await _admin.GetAsync(EvalUrl)).StatusCode);

        var keyClient = await api.ApiKeyClientAsync(_admin, envUrl);
        Assert.Equal(HttpStatusCode.Forbidden, (await keyClient.GetAsync($"/v1/organizations/{org}/projects")).StatusCode);
    }

    [Fact]
    public void Generated_keys_round_trip_their_organization()
    {
        var org = Guid.NewGuid();
        for (var i = 0; i < 200; i++) // the random part can contain '_' and '-'
        {
            Assert.True(ApiKeyToken.TryGetOrganization(ApiKeyToken.Generate(org), out var parsed));
            Assert.Equal(org, parsed);
        }
    }
}
