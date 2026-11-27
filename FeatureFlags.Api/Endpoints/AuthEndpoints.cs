using FeatureFlags.Api.Auditing;
using System.Security.Claims;
using FeatureFlags.Api.Auth;
using FeatureFlags.Api.Data;
using FeatureFlags.Core.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FeatureFlags.Api.Endpoints;

public record RegisterRequest(string OrganizationName, string Email, string Password);
public record LoginRequest(string Email, string Password);
public record TokenResponse(string Token, DateTime ExpiresAt, Guid OrganizationId, Guid UserId);

public static class AuthEndpoints
{
    // Verified against when the email is unknown, so both failures take about as long.
    private static readonly string DummyHash = new PasswordHasher<User>().HashPassword(null!, Guid.NewGuid().ToString());

    public static RouteGroupBuilder MapAuth(this RouteGroupBuilder g)
    {
        g.AllowAnonymous();

        // Signing up creates an organization and its first admin.
        g.MapPost("/register", async (RegisterRequest req, AppDbContext db, IPasswordHasher<User> hasher, TokenIssuer tokens) =>
        {
            var errors = Validation.Credentials(req.Email, req.Password);
            if (!Validation.IsValidName(req.OrganizationName)) errors["organizationName"] = ["Name is required (max 200 chars)."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var org = new Organization { Name = req.OrganizationName.Trim() };
            var user = new User { OrganizationId = org.Id, Email = Validation.NormalizeEmail(req.Email), Role = Role.Admin };
            user.PasswordHash = hasher.HashPassword(user, req.Password);
            db.Organizations.Add(org);
            db.Users.Add(user);
            db.Record(user.Id, user.Email, org.Id, "organization.created", org.Id, org.Name, after: new { org.Name });
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Results.Conflict(new { error = "That email is already registered." });
            }
            return Results.Created($"/v1/organizations/{org.Id}", Token(tokens, user));
        });

        g.MapPost("/login", async (LoginRequest req, AppDbContext db, IPasswordHasher<User> hasher, TokenIssuer tokens) =>
        {
            var email = Validation.NormalizeEmail(req.Email ?? "");
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == email);
            var verified = hasher.VerifyHashedPassword(user!, user?.PasswordHash ?? DummyHash, req.Password ?? "");
            return user is null || verified == PasswordVerificationResult.Failed
                ? Results.Unauthorized()
                : Results.Ok(Token(tokens, user));
        });

        return g;
    }

    private static TokenResponse Token(TokenIssuer tokens, User user)
    {
        var (token, expires) = tokens.Issue(user);
        return new(token, expires, user.OrganizationId, user.Id);
    }
}
