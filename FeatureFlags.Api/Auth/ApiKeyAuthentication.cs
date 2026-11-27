using System.Security.Claims;
using System.Text.Encodings.Web;
using FeatureFlags.Api.Caching;
using FeatureFlags.Api.Data;
using FeatureFlags.Core.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FeatureFlags.Api.Auth;

/// <summary>What a valid key is allowed to evaluate.</summary>
public record ApiKeyScope(Guid KeyId, string Project, string Environment);

public class ApiKeyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    AppDbContext db, EvaluationCache cache) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";
    public const string Header = "X-Api-Key";
    public const string KeyIdClaim = "key_id";
    public const string ProjectClaim = "project";
    public const string EnvironmentClaim = "environment";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? token = Request.Headers[Header];
        if (token is null) return AuthenticateResult.NoResult();
        if (!ApiKeyToken.TryGetOrganization(token, out var orgId)) return AuthenticateResult.Fail("Malformed API key.");

        var hash = ApiKeyToken.Hash(token);
        var scope = await cache.GetOrLoadAsync(orgId, $"apikey:{hash}", () => db.ApiKeys.AsNoTracking()
            .Where(k => k.Hash == hash && k.RevokedAt == null && k.Environment!.Project!.OrganizationId == orgId)
            .Select(k => new ApiKeyScope(k.Id, k.Environment!.Project!.Key, k.Environment.Key))
            .FirstOrDefaultAsync());
        if (scope is null) return AuthenticateResult.Fail("Unknown or revoked API key.");

        var identity = new ClaimsIdentity(
        [
            new Claim(Claims.Organization, orgId.ToString()),
            new Claim(KeyIdClaim, scope.KeyId.ToString()),
            new Claim(ProjectClaim, scope.Project),
            new Claim(EnvironmentClaim, scope.Environment),
        ], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}
