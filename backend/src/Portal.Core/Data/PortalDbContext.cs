using Microsoft.EntityFrameworkCore;
using Portal.Core.Domain;

namespace Portal.Core.Data;

/// <summary>
/// Portal database: the sub-app registry, per-user role grants and the audit
/// log (design.md §6).
/// </summary>
public class PortalDbContext(DbContextOptions<PortalDbContext> options) : DbContext(options)
{
    public DbSet<SubApplication> SubApplications => Set<SubApplication>();

    public DbSet<UserSubAppRole> UserSubAppRoles => Set<UserSubAppRole>();

    public DbSet<AuditLogEntry> AuditLogEntries => Set<AuditLogEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var subApplication = modelBuilder.Entity<SubApplication>();
        subApplication.HasKey(s => s.Id);
        subApplication.Property(s => s.Key).HasMaxLength(64);
        subApplication.HasIndex(s => s.Key).IsUnique();

        var userSubAppRole = modelBuilder.Entity<UserSubAppRole>();
        userSubAppRole.HasKey(r => r.Id);
        userSubAppRole.Property(r => r.UserSub).HasMaxLength(64);
        userSubAppRole.HasOne(r => r.SubApplication)
            .WithMany()
            .HasForeignKey(r => r.SubApplicationId)
            .OnDelete(DeleteBehavior.Cascade);
        userSubAppRole.HasIndex(r => new { r.UserSub, r.SubApplicationId }).IsUnique();

        var auditLogEntry = modelBuilder.Entity<AuditLogEntry>();
        auditLogEntry.HasKey(a => a.Id);
        auditLogEntry.Property(a => a.ActorSub).HasMaxLength(64);
        auditLogEntry.Property(a => a.Action).HasMaxLength(64);
        auditLogEntry.Property(a => a.Target).HasMaxLength(128);
        // Audit timestamps must be UTC: normalize on write and mark the kind
        // on read so values survive round-trips through any provider.
        auditLogEntry.Property(a => a.OccurredAt)
            .HasConversion(
                value => value.ToUniversalTime(),
                value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }
}
