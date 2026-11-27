using System.Net;
using System.Net.Http.Json;
using FeatureFlags.Api.Data;
using FeatureFlags.Api.Endpoints;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FeatureFlags.Tests.Integration;

[Collection("api")]
public class AuditTests(ApiFixture api)
{
    private readonly HttpClient _admin = api.CreateClient();

    private async Task<(Guid Org, string ProjectUrl)> Setup()
    {
        var org = await api.RegisterAsync(_admin);
        var projects = $"/v1/organizations/{org.Id}/projects";
        var project = (await (await _admin.PostAsJsonAsync(projects, new CreateProjectRequest("web", "Web")))
            .Content.ReadFromJsonAsync<ProjectResponse>())!;
        var url = $"{projects}/{project.Id}";
        (await _admin.PostAsJsonAsync($"{url}/environments", new CreateEnvironmentRequest("prod", "Prod"))).EnsureSuccessStatusCode();
        (await _admin.PostAsJsonAsync($"{url}/flags", new CreateFlagRequest("f", "F", null))).EnsureSuccessStatusCode();
        return (org.Id, url);
    }

    private async Task<List<AuditResponse>> Audit(Guid org) =>
        (await _admin.GetFromJsonAsync<Paged<AuditResponse>>($"/v1/organizations/{org}/audit?pageSize=100"))!.Items.ToList();

    [Fact]
    public async Task Flag_history_shows_who_changed_what_newest_first()
    {
        var (_, url) = await Setup();
        (await _admin.PutAsJsonAsync($"{url}/flags/f/environments/prod", new SetFlagStateRequest(true))).EnsureSuccessStatusCode();
        (await _admin.PutAsJsonAsync($"{url}/flags/f/environments/prod",
            new SetFlagStateRequest(true, RolloutPercentage: 25))).EnsureSuccessStatusCode();

        var history = (await _admin.GetFromJsonAsync<Paged<AuditResponse>>($"{url}/flags/f/history"))!.Items;

        Assert.Equal(["flag.state_changed", "flag.state_changed", "flag.created"], history.Select(h => h.Action));
        var latest = history[0];
        Assert.Equal("prod", latest.Environment);
        Assert.EndsWith("@example.com", latest.ActorEmail);
        Assert.Equal(100, latest.Before!.Value.GetProperty("rolloutPercentage").GetInt32());
        Assert.Equal(25, latest.After!.Value.GetProperty("rolloutPercentage").GetInt32());
        Assert.False(history[1].Before!.Value.GetProperty("enabled").GetBoolean());
        Assert.Null(history[2].Before);
    }

    [Fact]
    public async Task Deletes_are_recorded_and_a_reused_key_starts_a_fresh_history()
    {
        var (org, url) = await Setup();
        (await _admin.DeleteAsync($"{url}/flags/f")).EnsureSuccessStatusCode();
        (await _admin.PostAsJsonAsync($"{url}/flags", new CreateFlagRequest("f", "Again", null))).EnsureSuccessStatusCode();

        Assert.Single((await _admin.GetFromJsonAsync<Paged<AuditResponse>>($"{url}/flags/f/history"))!.Items);
        Assert.Contains(await Audit(org), a => a.Action == "flag.deleted" && a.EntityName == "f" && a.After is null);
    }

    [Fact]
    public async Task A_rejected_change_leaves_no_entry()
    {
        var (org, url) = await Setup();
        var before = (await Audit(org)).Count;
        var duplicate = await _admin.PostAsJsonAsync($"{url}/flags", new CreateFlagRequest("f", "F", null));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(before, (await Audit(org)).Count);
    }

    [Fact]
    public async Task History_survives_deleting_the_organization()
    {
        var (org, _) = await Setup();
        (await _admin.DeleteAsync($"/v1/organizations/{org}")).EnsureSuccessStatusCode();

        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.AuditEntries.AnyAsync(a => a.OrganizationId == org && a.Action == "organization.deleted"));
        Assert.True(await db.AuditEntries.AnyAsync(a => a.OrganizationId == org && a.Action == "flag.created"));
    }

    [Fact]
    public async Task Concurrent_state_writes_fail_cleanly_instead_of_losing_history()
    {
        var (_, url) = await Setup();
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            _admin.PutAsJsonAsync($"{url}/flags/f/environments/prod", new SetFlagStateRequest(true, RolloutPercentage: i * 10))));

        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));
        var history = (await _admin.GetFromJsonAsync<Paged<AuditResponse>>($"{url}/flags/f/history"))!.Items;
        Assert.Equal(responses.Count(r => r.IsSuccessStatusCode), history.Count(h => h.Action == "flag.state_changed"));
    }
}
