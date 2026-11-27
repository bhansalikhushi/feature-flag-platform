using FeatureFlags.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Environment = FeatureFlags.Core.Entities.Environment;

namespace FeatureFlags.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<Environment> Environments => Set<Environment>();
    public DbSet<Flag> Flags => Set<Flag>();
    public DbSet<FlagState> FlagStates => Set<FlagState>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Organization>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
        });

        b.Entity<User>(e =>
        {
            e.Property(x => x.Email).HasMaxLength(320);
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => x.Email).IsUnique();
            e.HasOne(x => x.Organization).WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AuditEntry>(e =>
        {
            e.Property(x => x.Before).HasColumnType("jsonb");
            e.Property(x => x.After).HasColumnType("jsonb");
            e.HasIndex(x => new { x.OrganizationId, x.CreatedAt });
            e.HasIndex(x => new { x.OrganizationId, x.EntityId, x.CreatedAt });
        });

        b.Entity<ApiKey>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Hash).HasMaxLength(64);
            e.Property(x => x.Hint).HasMaxLength(4);
            e.HasIndex(x => x.Hash).IsUnique();
            e.HasOne(x => x.Environment).WithMany().HasForeignKey(x => x.EnvironmentId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Project>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Name).HasMaxLength(200);
            // Keys are unique within an organization, not globally.
            e.HasIndex(x => new { x.OrganizationId, x.Key }).IsUnique();
            e.HasOne(x => x.Organization).WithMany(o => o.Projects).HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Environment>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Name).HasMaxLength(200);
            e.HasIndex(x => new { x.ProjectId, x.Key }).IsUnique();
            e.HasOne(x => x.Project).WithMany(p => p.Environments).HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Flag>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.HasIndex(x => new { x.ProjectId, x.Key }).IsUnique();
            e.HasOne(x => x.Project).WithMany(p => p.Flags).HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<FlagState>(e =>
        {
            e.HasKey(x => new { x.FlagId, x.EnvironmentId });
            // PostgreSQL's xmin: a concurrent write makes the save fail, so the audit "before" is never stale.
            e.Property<uint>("Version").IsRowVersion();
            e.OwnsMany(x => x.Rules, r =>
            {
                r.ToJson();
                r.OwnsMany(x => x.Conditions, c => c.Property(x => x.Operator).HasConversion<string>());
            });
            e.HasOne(x => x.Flag).WithMany(f => f.States).HasForeignKey(x => x.FlagId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Environment).WithMany().HasForeignKey(x => x.EnvironmentId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
