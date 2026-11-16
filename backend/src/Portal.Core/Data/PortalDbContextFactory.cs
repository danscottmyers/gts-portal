using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Portal.Core.Data;

/// <summary>
/// Lets <c>dotnet ef</c> build <see cref="PortalDbContext"/> at design time
/// without booting the API host or a DI container. Reads the connection
/// string from the PORTAL_DB environment variable, falling back to the dev
/// default below — this intentionally duplicates the value in
/// appsettings.Development.json; both are non-production local defaults.
/// Never used at runtime.
/// </summary>
public class PortalDbContextFactory : IDesignTimeDbContextFactory<PortalDbContext>
{
    public PortalDbContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable("PORTAL_DB")
            ?? "Host=localhost;Port=5432;Database=gts_portal;Username=portal;Password=portal-dev";

        var optionsBuilder = new DbContextOptionsBuilder<PortalDbContext>();
        optionsBuilder.UseNpgsql(connectionString);

        return new PortalDbContext(optionsBuilder.Options);
    }
}
