using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FeatureFlags.Tests.Integration;

[Collection("api")]
public class ApiDocsTests(ApiFixture api)
{
    [Theory]
    [InlineData("/swagger/index.html")]
    [InlineData("/openapi/v1.json")]
    public async Task Docs_are_open_without_credentials_in_development(string url) =>
        Assert.Equal(HttpStatusCode.OK, (await api.CreateClient().GetAsync(url)).StatusCode);

    [Fact]
    public async Task Root_redirects_to_the_page()
    {
        var client = api.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var res = await client.GetAsync("/");
        Assert.Equal("/swagger", res.Headers.Location?.ToString());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/swagger/index.html")]
    [InlineData("/openapi/v1.json")]
    public async Task Docs_are_hidden_when_disabled(string url)
    {
        using var app = api.WithWebHostBuilder(b => b.UseSetting("ApiDocs:Enabled", "false"));
        var res = await app.CreateClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode); // the fallback policy
    }

    [Fact]
    public async Task Each_operation_declares_the_credential_it_needs()
    {
        using var doc = JsonDocument.Parse(await api.CreateClient().GetStringAsync("/openapi/v1.json"));
        var paths = doc.RootElement.GetProperty("paths");

        string? Scheme(string path, string verb) =>
            paths.GetProperty(path).GetProperty(verb).TryGetProperty("security", out var security)
                ? security[0].EnumerateObject().Single().Name
                : null;

        Assert.Equal("ApiKey", Scheme("/v1/flags/evaluate", "get"));
        Assert.Equal("Bearer", Scheme("/v1/organizations/{orgId}", "get"));
        Assert.Null(Scheme("/v1/auth/login", "post"));
    }
}
