using Portal.Core.Domain;

namespace Portal.Core.SeedData;

/// <summary>
/// The iteration-one sub-app registry (design.md §5/§7): Weather grants
/// Viewer to every authenticated user via its default role. Pure data —
/// applied to the database at host startup by
/// <see cref="Portal.Core.Data.DbInitializer.SeedAsync"/> (insert-if-missing
/// by key, so a restart never overwrites what the database already holds).
/// </summary>
public static class SubAppRegistry
{
    public static IReadOnlyList<SubApplication> SubApplications { get; } =
    [
        new()
        {
            Key = "weather",
            Name = "Weather",
            Route = "/weather",
            DefaultRole = SubAppRole.Viewer,
            Enabled = true,
        },
    ];
}
