using System.Security.Claims;
using System.Text;
using FeatureFlags.Api.Data;
using FeatureFlags.Core.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace FeatureFlags.Api.Auth;

public static class Policies
{
    public const string Viewer = nameof(Role.Viewer);
    public const string Editor = nameof(Role.Editor);
    public const string Admin = nameof(Role.Admin);
    /// <summary>API key holders only; a user's token can't evaluate.</summary>
    public const string Evaluate = nameof(Evaluate);
}

public static class Claims
{
    public const string UserId = JwtRegisteredClaimNames.Sub;
    public const string Email = JwtRegisteredClaimNames.Email;
    public const string Organization = "org";
    public const string Role = "role";

    public static Guid GetUserId(this ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(UserId)!);
}

public class TokenIssuer(string signingKey)
{
    public const string Issuer = "feature-flags";
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    public static SymmetricSecurityKey Key(string signingKey) => new(Encoding.UTF8.GetBytes(signingKey));

    public (string Token, DateTime ExpiresAt) Issue(User user)
    {
        var expires = DateTime.UtcNow.Add(Lifetime);
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Issuer,
            Expires = expires,
            Subject = new ClaimsIdentity(
            [
                new Claim(Claims.UserId, user.Id.ToString()),
                new Claim(Claims.Organization, user.OrganizationId.ToString()),
            ]),
            SigningCredentials = new SigningCredentials(Key(signingKey), SecurityAlgorithms.HmacSha256),
        });
        return (token, expires);
    }
}

public static class AuthSetup
{
    public static void AddAppAuth(this WebApplicationBuilder builder)
    {
        var signingKey = builder.Configuration["Jwt:SigningKey"];
        if (signingKey is null || Encoding.UTF8.GetByteCount(signingKey) < 32)
            throw new InvalidOperationException("Jwt:SigningKey must be configured with at least 32 bytes.");

        builder.Services.AddSingleton(new TokenIssuer(signingKey));
        builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
        // The header decides which scheme reads the request.
        const string byHeader = "ByHeader";
        var auth = builder.Services.AddAuthentication(byHeader)
            .AddPolicyScheme(byHeader, null, o => o.ForwardDefaultSelector = http =>
                http.Request.Headers.ContainsKey(ApiKeyHandler.Header)
                    ? ApiKeyHandler.SchemeName
                    : JwtBearerDefaults.AuthenticationScheme)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyHandler>(ApiKeyHandler.SchemeName, null);
        auth.AddJwtBearer(o =>
        {
            o.MapInboundClaims = false;
            o.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = TokenIssuer.Issuer,
                ValidAudience = TokenIssuer.Issuer,
                IssuerSigningKey = TokenIssuer.Key(signingKey),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                RoleClaimType = Claims.Role,
                ClockSkew = TimeSpan.FromSeconds(30),
            };
            o.Events = new JwtBearerEvents { OnTokenValidated = AttachCurrentRole };
        });

        // Anything without an explicit policy still requires a signed-in user.
        builder.Services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireRole(Policies.Viewer, Policies.Editor, Policies.Admin).Build())
            .AddPolicy(Policies.Viewer, p => p.RequireRole(Policies.Viewer, Policies.Editor, Policies.Admin))
            .AddPolicy(Policies.Editor, p => p.RequireRole(Policies.Editor, Policies.Admin))
            .AddPolicy(Policies.Admin, p => p.RequireRole(Policies.Admin))
            .AddPolicy(Policies.Evaluate, p => p.AddAuthenticationSchemes(ApiKeyHandler.SchemeName)
                .RequireClaim(ApiKeyHandler.KeyIdClaim));
    }

    // The role comes from the database, not the token, so demoting or removing a user takes effect at once.
    private static async Task AttachCurrentRole(TokenValidatedContext context)
    {
        var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        var identity = (ClaimsIdentity)context.Principal!.Identity!;
        var userId = context.Principal.GetUserId();
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null)
        {
            context.Fail("User no longer exists.");
            return;
        }
        identity.AddClaim(new Claim(Claims.Role, user.Role.ToString()));
        identity.AddClaim(new Claim(Claims.Email, user.Email));
    }

    /// <summary>Hides every other organization: a mismatched id looks the same as a missing one.</summary>
    public static RouteGroupBuilder RequireOwnOrganization(this RouteGroupBuilder group)
    {
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var own = http.User.FindFirstValue(Claims.Organization);
            return Guid.TryParse(http.GetRouteValue("orgId") as string, out var requested)
                && Guid.TryParse(own, out var mine) && requested == mine
                    ? await next(context)
                    : Results.NotFound();
        });
        return group;
    }
}
