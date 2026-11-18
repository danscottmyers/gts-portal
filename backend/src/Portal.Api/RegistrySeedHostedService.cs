using Microsoft.EntityFrameworkCore;
using Portal.Core.Data;

namespace Portal.Api;

/// <summary>
/// Applies the database schema and the <see cref="SubAppRegistry"/> seed at
/// host startup — <see cref="RelationalDatabaseFacadeExtensions.MigrateAsync"/>
/// AHEAD of <see cref="DbInitializer.SeedAsync"/> (design.md §5: the
/// <c>sub_applications</c> table is the source of truth, the static registry
/// is its initial content). This is the wiring the Task 7 decision log
/// reserved for the Docker-gated pass: with it, a fresh database is
/// bootstrapped by the local loop alone — <c>docker compose up -d</c> then
/// <c>dotnet run</c> — with no manual <c>dotnet ef database update</c>:
/// migrations auto-apply, and the insert-if-missing seed re-applies on every
/// start (a restart is still a no-op).
///
/// Deliberately tolerant of an unusable database: the migrate stage and the
/// seed stage each sit in their OWN catch so the two failure classes log
/// DISTINCTLY (an operator must be able to tell "schema missing or stale"
/// from "registry empty or stale"), both log at Error, and startup
/// CONTINUES. Failing the boot here would take the whole portal down for
/// what the request path answers anyway (a 500 envelope from the global
/// error middleware). The DI scope and its <see cref="PortalDbContext"/> are
/// resolved once, BEFORE both guarded stages, and shared by them — that
/// resolution is plain DI wiring which cannot reflect database reachability
/// (no connection is opened until the first real command), so each catch
/// guards exactly the code that can touch the database. The migrate attempt
/// is skipped for non-relational providers — the test factories swap the
/// DbContext to EF InMemory, where migrations do not exist and the suites'
/// pinned behavior must not change. No work happens on stop.
///
/// Production note (P6M): app-side migrate-on-start is the iteration-one
/// posture. A deployment that ever runs more than one replica against the
/// same database may prefer init-container migrations (or a one-shot
/// migration job) instead — two replicas booting an empty database
/// simultaneously would race through the migration history. Nothing in the
/// portal's expected topology runs that way today; revisit if it ever does.
/// </summary>
public sealed class RegistrySeedHostedService(
    IServiceScopeFactory scopeFactory,
    ILogger<RegistrySeedHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();

        try
        {
            // InMemory (the test factories' provider) is not relational and
            // has no migrations; asking it to migrate would throw. Real
            // deployments always reach the MigrateAsync call.
            if (db.Database.IsRelational())
            {
                await db.Database.MigrateAsync(cancellationToken);
                logger.LogInformation("Database migrations applied.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Host shutdown during startup — not a migration failure; the
            // cancellation propagates for the host to handle.
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "Database migration failed; the schema may be missing or stale. " +
                "Continuing startup — requests that need the database answer 500 " +
                "envelopes from the global error middleware until it is applied.");
        }

        try
        {
            await DbInitializer.SeedAsync(db, cancellationToken);

            logger.LogInformation("Sub-app registry seed applied.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Host shutdown during startup — not a seeding failure; the
            // cancellation propagates for the host to handle.
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "Sub-app registry seeding failed; the registry may be empty or stale. " +
                "Continuing startup — role resolution and the registry endpoints will " +
                "answer from whatever the database currently holds.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
