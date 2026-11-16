using Portal.Core.Domain;

namespace Portal.Core.SeedData;

/// <summary>
/// The iteration-one sub-app registry (design.md §5/§7): Weather grants
/// Viewer to every authenticated user via its default role. Pure data —
/// applied to the database by startup seeding (later task), not here.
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
