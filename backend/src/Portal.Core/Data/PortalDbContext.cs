using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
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
        // design.md §6 names tables and columns in snake_case; EF's defaults
        // are PascalCase. Map every scalar column once so the entity classes
        // keep idiomatic C# names — future entities get the same treatment.
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                property.SetColumnName(ToSnakeCase(property.Name));
            }
        }

        var subApplication = modelBuilder.Entity<SubApplication>();
        subApplication.ToTable("sub_applications");
        subApplication.HasKey(s => s.Id);
        subApplication.Property(s => s.Key).HasMaxLength(64);
        subApplication.HasIndex(s => s.Key).IsUnique();

        var userSubAppRole = modelBuilder.Entity<UserSubAppRole>();
        userSubAppRole.ToTable("user_sub_app_roles");
        userSubAppRole.HasKey(r => r.Id);
        userSubAppRole.Property(r => r.UserSub).HasMaxLength(64);
        userSubAppRole.HasOne(r => r.SubApplication)
            .WithMany()
            .HasForeignKey(r => r.SubApplicationId)
            .OnDelete(DeleteBehavior.Cascade);
        userSubAppRole.HasIndex(r => new { r.UserSub, r.SubApplicationId }).IsUnique();

        var auditLogEntry = modelBuilder.Entity<AuditLogEntry>();
        auditLogEntry.ToTable("audit_log");
        auditLogEntry.HasKey(a => a.Id);
        auditLogEntry.Property(a => a.ActorSub).HasMaxLength(64);
        auditLogEntry.Property(a => a.Action).HasMaxLength(64);
        auditLogEntry.Property(a => a.Target).HasMaxLength(128);
        // Audit timestamps are UTC by contract — portal code always produces
        // Kind=Utc or Kind=Unspecified values, which are stored as-is; only
        // Kind=Local is converted defensively. Reads are always marked as Utc.
        auditLogEntry.Property(a => a.OccurredAt)
            .HasConversion(new ValueConverter<DateTime, DateTime>(
                value => NormalizeOnWrite(value),
                value => MarkUtcOnRead(value)));
    }

    /// <summary>
    /// Write side of the audit-timestamp contract: values pass through
    /// unchanged (portal code produces UTC — Kind=Utc or Kind=Unspecified);
    /// only Kind=Local is converted to UTC rather than being re-interpreted
    /// as unspecified local time.
    /// </summary>
    private static DateTime NormalizeOnWrite(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Local => value.ToUniversalTime(),
            // Utc and Unspecified are already UTC by contract; an unnamed
            // value (not expected to exist) passes through unchanged too.
            _ => value,
        };

    /// <summary>Read side of the audit-timestamp contract: values are always marked UTC.</summary>
    private static DateTime MarkUtcOnRead(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc);

    /// <summary>Converts a PascalCase CLR property name to its snake_case column name.</summary>
    private static string ToSnakeCase(string name) =>
        string.Concat(name.Select((c, i) =>
            i > 0 && char.IsUpper(c)
                ? "_" + char.ToLowerInvariant(c)
                : char.ToLowerInvariant(c).ToString()));
}
