using System.Net;
using System.Net.Http.Json;
using FeatureFlags.Api.Endpoints;
using Xunit;

namespace FeatureFlags.Tests.Integration;

[Collection("api")]
public class CrudTests(ApiFixture api)
{
    private readonly HttpClient _client = api.CreateClient();

    // Each registration signs the shared client in as that organization's admin.
    private Task<OrganizationResponse> CreateOrg(string name = "Acme") => api.RegisterAsync(_client, name);

    private async Task<ProjectResponse> CreateProject(Guid orgId, string key = "web")
    {
        var res = await _client.PostAsJsonAsync($"/v1/organizations/{orgId}/projects", new CreateProjectRequest(key, "Web"));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<ProjectResponse>())!;
    }

    [Fact]
    public async Task Organization_can_be_created_and_fetched()
    {
        var org = await CreateOrg("Globex");
        var fetched = await _client.GetFromJsonAsync<OrganizationResponse>($"/v1/organizations/{org.Id}");
        Assert.Equal("Globex", fetched!.Name);
    }

    [Fact]
    public async Task Organization_with_blank_name_is_rejected()
    {
        var res = await _client.PostAsJsonAsync("/v1/auth/register",
            new RegisterRequest("  ", ApiFixture.NewEmail(), ApiFixture.Password));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Duplicate_project_key_in_same_org_returns_conflict()
    {
        var org = await CreateOrg();
        await CreateProject(org.Id, "dup");
        var res = await _client.PostAsJsonAsync($"/v1/organizations/{org.Id}/projects", new CreateProjectRequest("dup", "Again"));
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
    }

    [Fact]
    public async Task Same_project_key_is_allowed_in_different_orgs()
    {
        var a = await CreateOrg("A");
        await CreateProject(a.Id, "shared");
        var b = await CreateOrg("B");
        await CreateProject(b.Id, "shared");
    }

    [Theory]
    [InlineData("Bad Key")]
    [InlineData("UPPER")]
    [InlineData("-leading")]
    [InlineData("")]
    public async Task Invalid_project_key_is_rejected(string key)
    {
        var org = await CreateOrg();
        var res = await _client.PostAsJsonAsync($"/v1/organizations/{org.Id}/projects", new CreateProjectRequest(key, "X"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Flag_state_is_set_per_environment()
    {
        var org = await CreateOrg();
        var project = await CreateProject(org.Id);
        var p = $"/v1/organizations/{org.Id}/projects/{project.Id}";

        await _client.PostAsJsonAsync($"{p}/environments", new CreateEnvironmentRequest("prod", "Production"));
        await _client.PostAsJsonAsync($"{p}/environments", new CreateEnvironmentRequest("dev", "Development"));
        await _client.PostAsJsonAsync($"{p}/flags", new CreateFlagRequest("checkout", "Checkout", null));

        var set = await _client.PutAsJsonAsync($"{p}/flags/checkout/environments/prod", new SetFlagStateRequest(true));
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);

        var flag = await _client.GetFromJsonAsync<FlagResponse>($"{p}/flags/checkout");
        var state = Assert.Single(flag!.States);
        Assert.Equal("prod", state.EnvironmentKey);
        Assert.True(state.Enabled);
    }

    [Fact]
    public async Task Setting_state_for_unknown_environment_returns_not_found()
    {
        var org = await CreateOrg();
        var project = await CreateProject(org.Id);
        var p = $"/v1/organizations/{org.Id}/projects/{project.Id}";
        await _client.PostAsJsonAsync($"{p}/flags", new CreateFlagRequest("f", "F", null));

        var res = await _client.PutAsJsonAsync($"{p}/flags/f/environments/nope", new SetFlagStateRequest(true));
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task One_organization_cannot_read_another_organizations_flags()
    {
        var owner = await CreateOrg("Owner");
        var project = await CreateProject(owner.Id);
        await _client.PostAsJsonAsync($"/v1/organizations/{owner.Id}/projects/{project.Id}/flags",
            new CreateFlagRequest("secret", "Secret", null));

        var intruder = await CreateOrg("Intruder"); // the client is now signed in as the intruder
        foreach (var orgId in new[] { owner.Id, intruder.Id })
        {
            var res = await _client.GetAsync($"/v1/organizations/{orgId}/projects/{project.Id}/flags/secret");
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }
    }
}
