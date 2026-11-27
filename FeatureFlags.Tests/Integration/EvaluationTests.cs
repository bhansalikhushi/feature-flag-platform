using System.Net;
using System.Net.Http.Json;
using FeatureFlags.Api.Endpoints;
using FeatureFlags.Core.Evaluation;

namespace FeatureFlags.Tests.Integration;

[Collection("api")]
public class EvaluationTests(ApiFixture api)
{
    private readonly HttpClient _client = api.CreateClient();

    private async Task<(HttpClient eval, string baseUrl)> Setup(string flagKey = "new-ui")
    {
        var org = await api.RegisterAsync(_client, "Eval Co");
        var baseUrl = $"/v1/organizations/{org.Id}/projects";
        var proj = await _client.PostAsJsonAsync(baseUrl, new CreateProjectRequest("web", "Web"));
        proj.EnsureSuccessStatusCode();
        var pid = (await proj.Content.ReadFromJsonAsync<ProjectResponse>())!.Id;
        baseUrl += $"/{pid}";
        var envRes = await _client.PostAsJsonAsync($"{baseUrl}/environments", new CreateEnvironmentRequest("prod", "Production"));
        var envId = (await envRes.Content.ReadFromJsonAsync<EnvironmentResponse>())!.Id;
        (await _client.PostAsJsonAsync($"{baseUrl}/flags", new CreateFlagRequest(flagKey, "New UI", null))).EnsureSuccessStatusCode();
        return (await api.ApiKeyClientAsync(_client, $"{baseUrl}/environments/{envId}"), baseUrl);
    }

    private Task<HttpResponseMessage> SetState(string baseUrl, bool enabled, List<RuleDto>? rules = null, string flag = "new-ui") =>
        _client.PutAsJsonAsync($"{baseUrl}/flags/{flag}/environments/prod", new SetFlagStateRequest(enabled, rules));

    private static Task<HttpResponseMessage> Eval(HttpClient eval, string query, string flag = "new-ui") =>
        eval.GetAsync($"/v1/flags/evaluate?flag={flag}&{query}");

    private static RuleDto CountryIn(params string[] c) => new([new("country", ConditionOperator.In, [.. c])]);

    [Fact]
    public async Task Flag_never_turned_on_evaluates_off()
    {
        var (eval, _) = await Setup();
        var body = await (await Eval(eval, "userId=u1")).Content.ReadFromJsonAsync<EvaluationResponse>();
        Assert.False(body!.Value);
        Assert.Equal("Disabled", body.Reason);
    }

    [Fact]
    public async Task Enabled_flag_without_rules_is_on()
    {
        var (eval, url) = await Setup();
        (await SetState(url, true)).EnsureSuccessStatusCode();
        var body = await (await Eval(eval, "userId=u1")).Content.ReadFromJsonAsync<EvaluationResponse>();
        Assert.True(body!.Value);
        Assert.Equal("Enabled", body.Reason);
    }

    [Fact]
    public async Task Rules_target_by_country_plan_and_role()
    {
        var (eval, url) = await Setup();
        var rules = new List<RuleDto>
        {
            new([new("country", ConditionOperator.In, ["US"]), new("plan", ConditionOperator.In, ["pro"])]),
            new([new("role", ConditionOperator.In, ["admin"])]),
        };
        (await SetState(url, true, rules)).EnsureSuccessStatusCode();

        async Task<EvaluationResponse> Q(string q) => (await (await Eval(eval, q)).Content.ReadFromJsonAsync<EvaluationResponse>())!;

        Assert.True((await Q("country=US&plan=pro")).Value);
        Assert.False((await Q("country=US&plan=free")).Value);
        var admin = await Q("role=admin");
        Assert.True(admin.Value);
        Assert.Equal(1, admin.MatchedRuleIndex);
        Assert.Equal("NoRuleMatch", (await Q("country=FR")).Reason);
    }

    [Fact]
    public async Task Rules_are_returned_when_reading_the_flag_and_survive_a_toggle_without_rules()
    {
        var (_, url) = await Setup();
        (await SetState(url, true, [CountryIn("US")])).EnsureSuccessStatusCode();
        // Omitting rules must leave them alone.
        var toggled = await (await SetState(url, false)).Content.ReadFromJsonAsync<FlagEnvironmentState>();
        Assert.Single(toggled!.Rules!);

        var flag = await _client.GetFromJsonAsync<FlagResponse>($"{url}/flags/new-ui");
        Assert.Equal("US", flag!.States.Single().Rules!.Single().Conditions.Single().Values.Single());

        // An empty list clears them.
        var cleared = await (await SetState(url, true, [])).Content.ReadFromJsonAsync<FlagEnvironmentState>();
        Assert.Empty(cleared!.Rules!);
    }

    [Fact]
    public async Task Rule_operators_are_readable_strings_on_the_wire()
    {
        var (_, url) = await Setup();
        var body = """{"enabled":true,"rules":[{"conditions":[{"attribute":"plan","operator":"NotIn","values":["free"]}]}]}""";
        var res = await _client.PutAsync($"{url}/flags/new-ui/environments/prod",
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        res.EnsureSuccessStatusCode();
        Assert.Contains("\"operator\":\"NotIn\"", await _client.GetStringAsync($"{url}/flags/new-ui"));
    }

    [Theory]
    [InlineData("planet")]
    [InlineData("")]
    public async Task Unknown_attribute_in_rule_is_rejected(string attribute)
    {
        var (_, url) = await Setup();
        var bad = new List<RuleDto> { new([new(attribute, ConditionOperator.In, ["x"])]) };
        Assert.Equal(HttpStatusCode.BadRequest, (await SetState(url, true, bad)).StatusCode);
    }

    [Fact]
    public async Task Rule_with_no_conditions_or_no_values_is_rejected()
    {
        var (_, url) = await Setup();
        Assert.Equal(HttpStatusCode.BadRequest, (await SetState(url, true, [new([])])).StatusCode);
        var noValues = new List<RuleDto> { new([new("country", ConditionOperator.In, [])]) };
        Assert.Equal(HttpStatusCode.BadRequest, (await SetState(url, true, noValues)).StatusCode);
    }

    [Fact]
    public async Task Missing_flag_parameter_returns_400()
    {
        var (eval, _) = await Setup();
        Assert.Equal(HttpStatusCode.BadRequest, (await eval.GetAsync("/v1/flags/evaluate?userId=u1")).StatusCode);
    }

    [Fact]
    public async Task Unknown_flag_returns_404()
    {
        var (eval, _) = await Setup();
        Assert.Equal(HttpStatusCode.NotFound, (await Eval(eval, "userId=u1", "nope")).StatusCode);
    }

    [Fact]
    public async Task A_key_only_sees_its_own_organization()
    {
        var (a, urlA) = await Setup();
        (await SetState(urlA, true)).EnsureSuccessStatusCode();
        var (b, _) = await Setup(); // same project/env/flag keys, never enabled
        Assert.False((await (await Eval(b, "userId=u1")).Content.ReadFromJsonAsync<EvaluationResponse>())!.Value);
        Assert.True((await (await Eval(a, "userId=u1")).Content.ReadFromJsonAsync<EvaluationResponse>())!.Value);
    }

    [Fact]
    public async Task Percentage_rollout_is_stable_and_survives_a_toggle_that_omits_it()
    {
        var (eval, url) = await Setup();
        (await _client.PutAsJsonAsync($"{url}/flags/new-ui/environments/prod",
            new SetFlagStateRequest(true, RolloutPercentage: 50))).EnsureSuccessStatusCode();

        // new-ui buckets: user-2 = 39 (inside 50%), user-1 = 82 (outside).
        async Task<EvaluationResponse> Q(string user) =>
            (await (await Eval(eval, $"userId={user}")).Content.ReadFromJsonAsync<EvaluationResponse>())!;
        Assert.True((await Q("user-2")).Value);
        Assert.True((await Q("user-2")).Value);
        Assert.Equal("RolloutExcluded", (await Q("user-1")).Reason);

        var toggled = await (await SetState(url, true)).Content.ReadFromJsonAsync<FlagEnvironmentState>();
        Assert.Equal(50, toggled!.RolloutPercentage);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public async Task Out_of_range_rollout_percentage_is_rejected(int percentage)
    {
        var (_, url) = await Setup();
        var res = await _client.PutAsJsonAsync($"{url}/flags/new-ui/environments/prod",
            new SetFlagStateRequest(true, RolloutPercentage: percentage));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }
}
