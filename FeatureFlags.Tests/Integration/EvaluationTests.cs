using System.Net;
using System.Net.Http.Json;
using FeatureFlags.Api.Endpoints;
using FeatureFlags.Core.Evaluation;

namespace FeatureFlags.Tests.Integration;

[Collection("api")]
public class EvaluationTests(ApiFixture api)
{
    private readonly HttpClient _client = api.CreateClient();

    private async Task<(Guid org, string baseUrl)> Setup(string flagKey = "new-ui")
    {
        var org = (await (await _client.PostAsJsonAsync("/v1/organizations", new CreateOrganizationRequest("Eval Co")))
            .Content.ReadFromJsonAsync<OrganizationResponse>())!;
        var baseUrl = $"/v1/organizations/{org.Id}/projects";
        var proj = await _client.PostAsJsonAsync(baseUrl, new CreateProjectRequest("web", "Web"));
        proj.EnsureSuccessStatusCode();
        var pid = (await proj.Content.ReadFromJsonAsync<ProjectResponse>())!.Id;
        baseUrl += $"/{pid}";
        (await _client.PostAsJsonAsync($"{baseUrl}/environments", new CreateEnvironmentRequest("prod", "Production"))).EnsureSuccessStatusCode();
        (await _client.PostAsJsonAsync($"{baseUrl}/flags", new CreateFlagRequest(flagKey, "New UI", null))).EnsureSuccessStatusCode();
        return (org.Id, baseUrl);
    }

    private Task<HttpResponseMessage> SetState(string baseUrl, bool enabled, List<RuleDto>? rules = null, string flag = "new-ui") =>
        _client.PutAsJsonAsync($"{baseUrl}/flags/{flag}/environments/prod", new SetFlagStateRequest(enabled, rules));

    private Task<HttpResponseMessage> Eval(Guid org, string query, string flag = "new-ui") =>
        _client.GetAsync($"/v1/flags/evaluate?org={org}&project=web&environment=prod&flag={flag}&{query}");

    private static RuleDto CountryIn(params string[] c) => new([new("country", ConditionOperator.In, [.. c])]);

    [Fact]
    public async Task Flag_never_turned_on_evaluates_off()
    {
        var (org, _) = await Setup();
        var body = await (await Eval(org, "userId=u1")).Content.ReadFromJsonAsync<EvaluationResponse>();
        Assert.False(body!.Value);
        Assert.Equal("Disabled", body.Reason);
    }

    [Fact]
    public async Task Enabled_flag_without_rules_is_on()
    {
        var (org, url) = await Setup();
        (await SetState(url, true)).EnsureSuccessStatusCode();
        var body = await (await Eval(org, "userId=u1")).Content.ReadFromJsonAsync<EvaluationResponse>();
        Assert.True(body!.Value);
        Assert.Equal("Enabled", body.Reason);
    }

    [Fact]
    public async Task Rules_target_by_country_plan_and_role()
    {
        var (org, url) = await Setup();
        var rules = new List<RuleDto>
        {
            new([new("country", ConditionOperator.In, ["US"]), new("plan", ConditionOperator.In, ["pro"])]),
            new([new("role", ConditionOperator.In, ["admin"])]),
        };
        (await SetState(url, true, rules)).EnsureSuccessStatusCode();

        async Task<EvaluationResponse> Q(string q) => (await (await Eval(org, q)).Content.ReadFromJsonAsync<EvaluationResponse>())!;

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
    public async Task Missing_required_query_parameters_return_400()
    {
        var res = await _client.GetAsync("/v1/flags/evaluate?userId=u1");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Unknown_flag_environment_or_wrong_org_returns_404()
    {
        var (org, _) = await Setup();
        Assert.Equal(HttpStatusCode.NotFound, (await Eval(org, "userId=u1", "nope")).StatusCode);
        var res = await _client.GetAsync($"/v1/flags/evaluate?org={org}&project=web&environment=nope&flag=new-ui");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Eval(Guid.NewGuid(), "userId=u1")).StatusCode);
    }

    [Fact]
    public async Task Evaluation_does_not_leak_flags_across_organizations()
    {
        var (orgA, urlA) = await Setup();
        (await SetState(urlA, true)).EnsureSuccessStatusCode();
        var (orgB, _) = await Setup(); // same project/env/flag keys, never enabled
        var b = await (await Eval(orgB, "userId=u1")).Content.ReadFromJsonAsync<EvaluationResponse>();
        Assert.False(b!.Value);
        var a = await (await Eval(orgA, "userId=u1")).Content.ReadFromJsonAsync<EvaluationResponse>();
        Assert.True(a!.Value);
    }

    [Fact]
    public async Task Percentage_rollout_is_stable_and_survives_a_toggle_that_omits_it()
    {
        var (org, url) = await Setup();
        (await _client.PutAsJsonAsync($"{url}/flags/new-ui/environments/prod",
            new SetFlagStateRequest(true, RolloutPercentage: 50))).EnsureSuccessStatusCode();

        // new-ui buckets: user-2 = 39 (inside 50%), user-1 = 82 (outside).
        async Task<EvaluationResponse> Q(string user) =>
            (await (await Eval(org, $"userId={user}")).Content.ReadFromJsonAsync<EvaluationResponse>())!;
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
