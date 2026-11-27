using System.Net;
using System.Net.Http.Json;
using FeatureFlags.Api.Endpoints;

namespace FeatureFlags.Tests.Integration;

[Collection("api")]
public class ManagementTests(ApiFixture api)
{
    private readonly HttpClient _client = api.CreateClient();

    private async Task<T> Send<T>(HttpMethod method, string url, object? body = null)
    {
        var res = await _client.SendAsync(new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType()),
        });
        Assert.True(res.IsSuccessStatusCode, $"{method} {url} returned {(int)res.StatusCode}");
        return (await res.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<HttpStatusCode> Status(HttpMethod method, string url, object? body = null) =>
        (await _client.SendAsync(new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType()),
        })).StatusCode;

    [Fact]
    public async Task Every_resource_can_be_read_updated_and_deleted()
    {
        var org = await api.RegisterAsync(_client, "Before");
        var orgUrl = $"/v1/organizations/{org.Id}";
        var renamed = await Send<OrganizationResponse>(HttpMethod.Put, orgUrl, new UpdateOrganizationRequest("After"));
        Assert.Equal("After", renamed.Name);

        var project = await Send<ProjectResponse>(HttpMethod.Post, $"{orgUrl}/projects", new CreateProjectRequest("web", "Web"));
        var projectUrl = $"{orgUrl}/projects/{project.Id}";
        await Send<ProjectResponse>(HttpMethod.Put, projectUrl, new UpdateProjectRequest("Website"));
        Assert.Equal("Website", (await Send<ProjectResponse>(HttpMethod.Get, projectUrl)).Name);

        var env = await Send<EnvironmentResponse>(HttpMethod.Post, $"{projectUrl}/environments", new CreateEnvironmentRequest("dev", "Dev"));
        Assert.Equal("dev", Assert.Single((await Send<Paged<EnvironmentResponse>>(HttpMethod.Get, $"{projectUrl}/environments")).Items).Key);

        await Send<FlagResponse>(HttpMethod.Post, $"{projectUrl}/flags", new CreateFlagRequest("f", "F", null));
        await Send<FlagResponse>(HttpMethod.Put, $"{projectUrl}/flags/f", new UpdateFlagRequest("Renamed", "Why it exists"));
        var flag = await Send<FlagResponse>(HttpMethod.Get, $"{projectUrl}/flags/f");
        Assert.Equal(("Renamed", "Why it exists"), (flag.Name, flag.Description));
        Assert.Single((await Send<Paged<FlagResponse>>(HttpMethod.Get, $"{projectUrl}/flags")).Items);

        foreach (var url in new[] { $"{projectUrl}/flags/f", $"{projectUrl}/environments/{env.Id}", projectUrl })
        {
            Assert.Equal(HttpStatusCode.NoContent, await Status(HttpMethod.Delete, url));
            Assert.Equal(HttpStatusCode.NotFound, await Status(HttpMethod.Delete, url));
        }
        Assert.Equal(HttpStatusCode.NotFound, await Status(HttpMethod.Get, projectUrl));
    }

    [Fact]
    public async Task Invalid_updates_are_rejected()
    {
        var org = await api.RegisterAsync(_client);
        var orgUrl = $"/v1/organizations/{org.Id}";
        var project = await Send<ProjectResponse>(HttpMethod.Post, $"{orgUrl}/projects", new CreateProjectRequest("web", "Web"));
        var projectUrl = $"{orgUrl}/projects/{project.Id}";
        await Send<FlagResponse>(HttpMethod.Post, $"{projectUrl}/flags", new CreateFlagRequest("f", "F", null));
        var tooLong = new string('x', 1001);

        Assert.Equal(HttpStatusCode.BadRequest, await Status(HttpMethod.Put, orgUrl, new UpdateOrganizationRequest(" ")));
        Assert.Equal(HttpStatusCode.BadRequest, await Status(HttpMethod.Put, projectUrl, new UpdateProjectRequest("")));
        Assert.Equal(HttpStatusCode.BadRequest, await Status(HttpMethod.Put, $"{projectUrl}/flags/f", new UpdateFlagRequest("", null)));
        Assert.Equal(HttpStatusCode.BadRequest,
            await Status(HttpMethod.Put, $"{projectUrl}/flags/f", new UpdateFlagRequest("F", tooLong)));
        Assert.Equal(HttpStatusCode.BadRequest,
            await Status(HttpMethod.Post, $"{projectUrl}/flags", new CreateFlagRequest("g", "G", tooLong)));
    }
}
