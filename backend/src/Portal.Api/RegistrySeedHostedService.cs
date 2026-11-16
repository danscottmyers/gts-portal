using Microsoft.EntityFrameworkCore;
using Portal.Core.Data;

namespace Portal.Api;

/// <summary>
/// Applies the <see cref="SubAppRegistry"/> seed at host startup
/// (design.md §5: the <c>sub_applications</c> table is the source of truth,
/// the static registry is its initial content) through
/// <see cref="DbInitializer.SeedAsync"/> — insert-if-missing by key, so a
/// restart is a no-op.
///
/// Deliberately tolerant of an unusable database: migrations are not applied
/// in local development yet and Postgres is not guaranteed to be up (no
/// Docker in the current loop), so a seeding failure is logged at Error —
/// the registry the endpoints read is then empty or stale — and startup
/// continues. Failing the boot here would take the whole portal down for
/// what the request path answers anyway (a 500 envelope from the global
/// error middleware); the Docker-gated pass owns wiring
/// <c>Migrate()</c> ahead of the seed. No work happens on stop.
/// </summary>
public sealed class RegistrySeedHostedService(
    IServiceScopeFactory scopeFactory,
    ILogger<RegistrySeedHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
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
