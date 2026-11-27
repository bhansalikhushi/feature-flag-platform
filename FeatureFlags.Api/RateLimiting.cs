using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using FeatureFlags.Api.Auth;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace FeatureFlags.Api;

public class RateLimitSettings
{
    public int AuthPerMinute { get; set; } = 10;
    public int ManagementPerMinute { get; set; } = 300;
    public int EvaluationPerSecond { get; set; } = 100;
    public int EvaluationBurst { get; set; } = 200;
}

public static class RateLimiting
{
    public const string Auth = "auth";
    public const string Management = "management";
    public const string Evaluation = "evaluation";

    public static void AddAppRateLimiting(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<RateLimitSettings>(builder.Configuration.GetSection("RateLimits"));
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                return ValueTask.CompletedTask;
            };

            // Login and registration: per address, to slow password guessing.
            o.AddPolicy(Auth, http => PerMinute(Address(http), Settings(http).AuthPerMinute));

            o.AddPolicy(Management, http =>
                PerMinute(http.User.FindFirstValue(Claims.UserId) ?? Address(http), Settings(http).ManagementPerMinute));

            // Evaluation: per API key, steady rate with room for bursts.
            o.AddPolicy(Evaluation, http =>
            {
                var settings = Settings(http);
                var caller = http.User.FindFirstValue(ApiKeyHandler.KeyIdClaim) ?? Address(http);
                return RateLimitPartition.GetTokenBucketLimiter(caller, _ => new TokenBucketRateLimiterOptions
                {
                    TokenLimit = settings.EvaluationBurst,
                    TokensPerPeriod = settings.EvaluationPerSecond,
                    ReplenishmentPeriod = TimeSpan.FromSeconds(1),
                    QueueLimit = 0,
                });
            });
        });
    }

    private static RateLimitSettings Settings(HttpContext http) =>
        http.RequestServices.GetRequiredService<IOptions<RateLimitSettings>>().Value;

    private static string Address(HttpContext http) => $"ip:{http.Connection.RemoteIpAddress}";

    private static RateLimitPartition<string> PerMinute(string caller, int limit) =>
        RateLimitPartition.GetFixedWindowLimiter(caller, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        });
}
