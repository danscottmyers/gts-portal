namespace Portal.Api.Auth;

/// <summary>
/// Decides who the config-declared bootstrap portal admins are (design.md
/// §6): <c>Portal:SeedAdmins</c> lists Keycloak identifiers — a GUID
/// <c>sub</c> OR a <c>preferred_username</c> — semicolon-separated, exact
/// match. The grant is synthetic and never written to the database: the
/// authorization handler passes matched users through any sub-app policy,
/// and <c>GET /api/v1/me</c> surfaces the grant as <c>isPortalAdmin</c> so
/// the SPA's PermissionGuard does not lock a bootstrap admin out. One
/// matcher serves both surfaces so they cannot drift.
/// </summary>
public sealed class SeedAdminMatcher(IConfiguration configuration)
{
    private const string SeedAdminsConfigKey = "Portal:SeedAdmins";

    /// <summary>
    /// True when either identifier is listed in <c>Portal:SeedAdmins</c>.
    /// Blank inputs are simply never listed. Matching is exact and case
    /// sensitive per the config contract; empty or missing config means
    /// nobody is a seed admin.
    /// </summary>
    public bool IsSeedAdmin(string? userSub, string? preferredUsername)
    {
        var seedAdmins = ParseSeedAdmins();
        return (userSub is { } sub && seedAdmins.Contains(sub))
            || (preferredUsername is { } username && seedAdmins.Contains(username));
    }

    /// <summary>Parses <c>Portal:SeedAdmins</c> (semicolon-separated).</summary>
    private IReadOnlySet<string> ParseSeedAdmins() =>
        (configuration[SeedAdminsConfigKey] ?? string.Empty)
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);
}
