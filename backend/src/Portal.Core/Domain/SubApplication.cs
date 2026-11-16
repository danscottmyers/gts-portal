namespace Portal.Core.Domain;

/// <summary>
/// A sub-app registered in the portal (design.md §6). The registry row is the
/// source of truth for navigation and for the default role granted to every
/// authenticated user.
/// </summary>
public class SubApplication
{
    public int Id { get; set; }

    /// <summary>Stable identifier, e.g. "weather"; unique.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Display name used in navigation, e.g. "Weather".</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional navigation icon identifier.</summary>
    public string? Icon { get; set; }

    /// <summary>Front-end route served for this sub-app, e.g. "/weather".</summary>
    public string Route { get; set; } = string.Empty;

    /// <summary>
    /// Role granted to every authenticated user when they hold no explicit
    /// row; null means the sub-app grants nobody access by default.
    /// </summary>
    public SubAppRole? DefaultRole { get; set; }

    /// <summary>Disabled sub-apps are hidden and never grant access.</summary>
    public bool Enabled { get; set; }
}
