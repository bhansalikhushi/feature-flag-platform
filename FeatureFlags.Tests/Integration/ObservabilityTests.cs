using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using FeatureFlags.Api.Endpoints;
using FeatureFlags.Api.Observability;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FeatureFlags.Tests.Integration;

[Collection("api")]
public class ObservabilityTests(ApiFixture api)
{
    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task Health_endpoints_are_open_and_healthy(string url) =>
        Assert.Equal(HttpStatusCode.OK, (await api.CreateClient().GetAsync(url)).StatusCode);

    /// <summary>An organization with one enabled flag, and a key to evaluate it.</summary>
    private async Task<string> SeedKey()
    {
        var admin = api.CreateClient();
        var org = await api.RegisterAsync(admin);
        var projects = $"/v1/organizations/{org.Id}/projects";
        var project = (await (await admin.PostAsJsonAsync(projects, new CreateProjectRequest("web", "Web")))
            .Content.ReadFromJsonAsync<ProjectResponse>())!;
        var url = $"{projects}/{project.Id}";
        var env = (await (await admin.PostAsJsonAsync($"{url}/environments", new CreateEnvironmentRequest("prod", "Prod")))
            .Content.ReadFromJsonAsync<EnvironmentResponse>())!;
        (await admin.PostAsJsonAsync($"{url}/flags", new CreateFlagRequest("f", "F", null))).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"{url}/flags/f/environments/prod", new SetFlagStateRequest(true))).EnsureSuccessStatusCode();
        var keyed = await api.ApiKeyClientAsync(admin, $"{url}/environments/{env.Id}");
        return keyed.DefaultRequestHeaders.GetValues("X-Api-Key").Single();
    }

    [Fact]
    public async Task Evaluations_are_counted_and_logs_leave_out_user_data()
    {
        var key = await SeedKey();
        var logs = new CapturingLoggerProvider();
        using var app = api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", key);

        var counted = new ConcurrentBag<string>();
        var meters = app.Services.GetRequiredService<IMeterFactory>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                // Only this server's meters, not those of tests running in parallel.
                if (instrument.Meter.Name == Telemetry.MeterName && instrument.Meter.Scope == meters)
                    l.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
            counted.Add($"{instrument.Name} {string.Join(",", tags.ToArray().Select(t => $"{t.Key}={t.Value}"))}"));
        listener.Start();

        for (var i = 0; i < 2; i++)
            (await client.GetAsync("/v1/flags/evaluate?flag=f&userId=secret-user-42")).EnsureSuccessStatusCode();

        Assert.Equal(2, counted.Count(c => c == "ff.evaluations value=True,reason=Enabled"));
        Assert.Contains("ff.cache.lookups kind=flag,result=miss", counted);
        Assert.Contains("ff.cache.lookups kind=flag,result=hit", counted);

        Assert.Contains(logs.Messages, m => m.StartsWith("GET /v1/flags/evaluate responded 200"));
        Assert.DoesNotContain(logs.Messages, m => m.Contains("secret-user-42") || m.Contains(key));
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Capture(Messages);
        public void Dispose() { }

        private sealed class Capture(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex,
                Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, ex));
        }
    }
}
