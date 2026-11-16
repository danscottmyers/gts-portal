using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Portal.Core.Data;
using Portal.Core.Domain;
using Portal.Core.SeedData;

namespace Portal.Core.Tests.Data;

/// <summary>
/// The registry seeding contract (design.md §5: the <c>sub_applications</c>
/// table is the source of truth, the static <see cref="SubAppRegistry"/> is
/// its initial content): startup seeding is IDEMPOTENT — rows missing by key
/// are inserted, existing rows are left exactly as found (the database is
/// the source of truth once populated, so a re-run must never overwrite
/// operator changes), and an empty database is a normal starting point.
/// Runs against the EF Core InMemory provider like the other Core tests.
/// </summary>
public class DbInitializerTests
{
    private static PortalDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<PortalDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new PortalDbContext(options);
    }

    [Fact]
    public async Task Seeding_an_empty_database_inserts_the_registry_rows()
    {
        // Arrange
        using var db = CreateContext();

        // Act
        await DbInitializer.SeedAsync(db);

        // Assert — the iteration-one registry: weather, enabled, default Viewer.
        var weather = await db.SubApplications.SingleAsync(app => app.Key == "weather");
        weather.Name.Should().Be("Weather");
        weather.Route.Should().Be("/weather");
        weather.DefaultRole.Should().Be(SubAppRole.Viewer);
        weather.Enabled.Should().BeTrue();
    }

    [Fact]
    public async Task Seeding_twice_leaves_exactly_one_row_per_registry_key()
    {
        // Arrange — the idempotency contract: a restart re-runs the seed and
        // must not duplicate anything.
        using var db = CreateContext();

        // Act
        await DbInitializer.SeedAsync(db);
        await DbInitializer.SeedAsync(db);

        // Assert
        (await db.SubApplications.CountAsync(app => app.Key == "weather")).Should().Be(1);
        db.SubApplications.Count().Should().Be(SubAppRegistry.SubApplications.Count);
    }

    [Fact]
    public async Task Seeding_never_overwrites_an_existing_registry_row()
    {
        // Arrange — the database is the source of truth: an operator may have
        // renamed or disabled a sub-app since the seed first ran.
        using var db = CreateContext();
        db.SubApplications.Add(new SubApplication
        {
            Key = "weather",
            Name = "Weather (operator-renamed)",
            Route = "/weather",
            DefaultRole = null,
            Enabled = false,
        });
        await db.SaveChangesAsync();

        // Act
        await DbInitializer.SeedAsync(db);

        // Assert — the row is untouched; nothing new was inserted.
        var weather = await db.SubApplications.SingleAsync(app => app.Key == "weather");
        weather.Name.Should().Be("Weather (operator-renamed)");
        weather.DefaultRole.Should().BeNull();
        weather.Enabled.Should().BeFalse();
        db.SubApplications.Count().Should().Be(1);
    }

    [Fact]
    public async Task Seeding_a_partially_populated_database_fills_only_the_gaps()
    {
        // Arrange — one registry row already present, one missing.
        using var db = CreateContext();
        db.SubApplications.Add(new SubApplication
        {
            Key = SubAppRegistry.SubApplications[0].Key,
            Name = "Kept as-is",
            Route = "/kept",
            DefaultRole = null,
            Enabled = false,
        });
        await db.SaveChangesAsync();
        var before = await db.SubApplications.CountAsync();

        // Act
        await DbInitializer.SeedAsync(db);

        // Assert — the registry's remaining rows were added, the existing one kept.
        (await db.SubApplications.CountAsync()).Should().Be(before + SubAppRegistry.SubApplications.Count - 1);
        (await db.SubApplications.SingleAsync(app => app.Key == SubAppRegistry.SubApplications[0].Key))
            .Name.Should().Be("Kept as-is");
    }
}
