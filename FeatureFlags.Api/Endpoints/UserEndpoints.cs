using FeatureFlags.Api.Auditing;
using System.Security.Claims;
using System.Text.Json.Serialization;
using FeatureFlags.Api.Auth;
using FeatureFlags.Api.Data;
using FeatureFlags.Core.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FeatureFlags.Api.Endpoints;

public record CreateUserRequest(string Email, string Password, [property: JsonConverter(typeof(JsonStringEnumConverter<Role>))] Role Role);
public record ChangeRoleRequest([property: JsonConverter(typeof(JsonStringEnumConverter<Role>))] Role Role);
public record UserResponse(Guid Id, string Email, [property: JsonConverter(typeof(JsonStringEnumConverter<Role>))] Role Role, DateTime CreatedAt);

public static class UserEndpoints
{
    public static RouteGroupBuilder MapUsers(this RouteGroupBuilder org)
    {
        var g = org.MapGroup("/users").RequireAuthorization(Policies.Admin);

        g.MapGet("/", async (Guid orgId, AppDbContext db) =>
            await db.Users.AsNoTracking().Where(u => u.OrganizationId == orgId).OrderBy(u => u.Email)
                .Select(u => new UserResponse(u.Id, u.Email, u.Role, u.CreatedAt)).ToListAsync());

        g.MapPost("/", async (Guid orgId, CreateUserRequest req, AppDbContext db, IPasswordHasher<User> hasher,
            ClaimsPrincipal actor) =>
        {
            var errors = Validation.Credentials(req.Email, req.Password);
            if (!Enum.IsDefined(req.Role)) errors["role"] = ["Unknown role."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var user = new User { OrganizationId = orgId, Email = Validation.NormalizeEmail(req.Email), Role = req.Role };
            user.PasswordHash = hasher.HashPassword(user, req.Password);
            db.Users.Add(user);
            db.Record(actor, orgId, "user.created", user.Id, user.Email, after: new { Role = user.Role.ToString() });
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Results.Conflict(new { error = "That email is already registered." });
            }
            return Results.Created($"/v1/organizations/{orgId}/users/{user.Id}", ToResponse(user));
        });

        g.MapPut("/{userId:guid}", async (Guid orgId, Guid userId, ChangeRoleRequest req, AppDbContext db, ClaimsPrincipal actor) =>
        {
            if (!Enum.IsDefined(req.Role))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["role"] = ["Unknown role."] });

            await using var tx = await LockOrganization(db, orgId);
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.OrganizationId == orgId);
            if (user is null) return Results.NotFound();
            if (req.Role != Role.Admin && await IsLastAdmin(db, user)) return LastAdmin();

            db.Record(actor, orgId, "user.role_changed", user.Id, user.Email,
                new { Role = user.Role.ToString() }, new { Role = req.Role.ToString() });
            user.Role = req.Role;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(ToResponse(user));
        });

        g.MapDelete("/{userId:guid}", async (Guid orgId, Guid userId, AppDbContext db, ClaimsPrincipal actor) =>
        {
            await using var tx = await LockOrganization(db, orgId);
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.OrganizationId == orgId);
            if (user is null) return Results.NotFound();
            if (await IsLastAdmin(db, user)) return LastAdmin();

            db.Users.Remove(user);
            db.Record(actor, orgId, "user.deleted", user.Id, user.Email, before: new { Role = user.Role.ToString() });
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.NoContent();
        });

        return org;
    }

    // Serialises admin changes, so two admins can't demote each other at the same moment and leave none.
    private static async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> LockOrganization(AppDbContext db, Guid orgId)
    {
        var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"""SELECT 1 FROM "Organizations" WHERE "Id" = {orgId} FOR UPDATE""");
        return tx;
    }

    private static async Task<bool> IsLastAdmin(AppDbContext db, User user) =>
        user.Role == Role.Admin
        && !await db.Users.AnyAsync(u => u.OrganizationId == user.OrganizationId && u.Role == Role.Admin && u.Id != user.Id);

    private static IResult LastAdmin() => Results.Conflict(new { error = "An organization must keep at least one admin." });

    private static UserResponse ToResponse(User u) => new(u.Id, u.Email, u.Role, u.CreatedAt);
}
