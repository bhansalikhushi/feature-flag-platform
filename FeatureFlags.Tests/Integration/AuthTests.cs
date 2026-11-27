using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FeatureFlags.Api.Auth;
using FeatureFlags.Api.Endpoints;
using FeatureFlags.Core.Entities;

namespace FeatureFlags.Tests.Integration;

[Collection("api")]
public class AuthTests(ApiFixture api)
{
    private readonly HttpClient _admin = api.CreateClient();

    private async Task<(HttpClient Client, UserResponse User)> AddUser(Guid orgId, Role role)
    {
        var email = ApiFixture.NewEmail();
        var created = await _admin.PostAsJsonAsync($"/v1/organizations/{orgId}/users",
            new CreateUserRequest(email, ApiFixture.Password, role));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var client = api.CreateClient();
        var login = await client.PostAsJsonAsync("/v1/auth/login", new LoginRequest(email.ToUpperInvariant(), ApiFixture.Password));
        var token = (await login.Content.ReadFromJsonAsync<TokenResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        return (client, (await created.Content.ReadFromJsonAsync<UserResponse>())!);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-token")]
    public async Task Requests_without_a_valid_token_are_unauthorized(string? token)
    {
        var org = await api.RegisterAsync(_admin);
        var client = api.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/v1/organizations/{org.Id}")).StatusCode);
    }

    [Fact]
    public async Task Token_signed_with_another_key_is_rejected()
    {
        var org = await api.RegisterAsync(_admin);
        var me = (await _admin.GetFromJsonAsync<Paged<UserResponse>>($"/v1/organizations/{org.Id}/users"))!.Items.Single();
        var forged = new TokenIssuer(new string('x', 40))
            .Issue(new User { Id = me.Id, OrganizationId = org.Id, Email = me.Email }).Token;
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", forged);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/v1/organizations/{org.Id}")).StatusCode);
    }

    [Fact]
    public async Task Wrong_password_and_unknown_email_both_fail_to_log_in()
    {
        var email = ApiFixture.NewEmail();
        (await _admin.PostAsJsonAsync("/v1/auth/register", new RegisterRequest("A", email, ApiFixture.Password))).EnsureSuccessStatusCode();
        var wrong = await _admin.PostAsJsonAsync("/v1/auth/login", new LoginRequest(email, "wrong-password-here"));
        var unknown = await _admin.PostAsJsonAsync("/v1/auth/login", new LoginRequest(ApiFixture.NewEmail(), ApiFixture.Password));
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
    }

    [Fact]
    public async Task Duplicate_email_and_short_password_are_rejected()
    {
        var email = ApiFixture.NewEmail();
        (await _admin.PostAsJsonAsync("/v1/auth/register", new RegisterRequest("A", email, ApiFixture.Password))).EnsureSuccessStatusCode();
        var duplicate = await _admin.PostAsJsonAsync("/v1/auth/register", new RegisterRequest("B", email, ApiFixture.Password));
        var weak = await _admin.PostAsJsonAsync("/v1/auth/register", new RegisterRequest("C", ApiFixture.NewEmail(), "short"));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
    }

    [Fact]
    public async Task Roles_limit_what_a_user_can_do()
    {
        var org = await api.RegisterAsync(_admin);
        var projects = $"/v1/organizations/{org.Id}/projects";
        var (viewer, _) = await AddUser(org.Id, Role.Viewer);
        var (editor, _) = await AddUser(org.Id, Role.Editor);

        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync(projects)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewer.PostAsJsonAsync(projects, new CreateProjectRequest("v", "V"))).StatusCode);

        var created = await editor.PostAsJsonAsync(projects, new CreateProjectRequest("e", "E"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<ProjectResponse>())!.Id;
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.DeleteAsync($"{projects}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync($"/v1/organizations/{org.Id}/users")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"{projects}/{id}")).StatusCode);
    }

    [Fact]
    public async Task Demoting_or_removing_a_user_applies_to_their_existing_token()
    {
        var org = await api.RegisterAsync(_admin);
        var projects = $"/v1/organizations/{org.Id}/projects";
        var (client, user) = await AddUser(org.Id, Role.Editor);
        var userUrl = $"/v1/organizations/{org.Id}/users/{user.Id}";

        (await _admin.PutAsJsonAsync(userUrl, new ChangeRoleRequest(Role.Viewer))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsJsonAsync(projects, new CreateProjectRequest("x", "X"))).StatusCode);

        (await _admin.DeleteAsync(userUrl)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(projects)).StatusCode);
    }

    [Fact]
    public async Task The_last_admin_cannot_be_demoted_or_removed()
    {
        var org = await api.RegisterAsync(_admin);
        var me = (await _admin.GetFromJsonAsync<Paged<UserResponse>>($"/v1/organizations/{org.Id}/users"))!.Items.Single();
        var url = $"/v1/organizations/{org.Id}/users/{me.Id}";
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.PutAsJsonAsync(url, new ChangeRoleRequest(Role.Editor))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.DeleteAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Admin_of_one_organization_cannot_touch_another()
    {
        var victim = await api.RegisterAsync(api.CreateClient(), "Victim");
        await api.RegisterAsync(_admin, "Attacker");
        var url = $"/v1/organizations/{victim.Id}";

        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync($"{url}/users")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _admin.PostAsJsonAsync($"{url}/projects", new CreateProjectRequest("p", "P"))).StatusCode);
    }
}
