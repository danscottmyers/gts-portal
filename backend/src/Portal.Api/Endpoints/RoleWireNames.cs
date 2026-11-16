using Portal.Core.Domain;

namespace Portal.Api.Endpoints;

/// <summary>
/// The wire vocabulary for roles, shared by every endpoint that serializes
/// one (design.md §6): lowercase "viewer" | "contributor" | "admin",
/// matching the database rows' names. One helper so the endpoint groups
/// cannot drift into different spellings of the same contract.
/// </summary>
public static class RoleWireNames
{
    /// <summary>The lowercase wire name of a sub-app role.</summary>
    public static string ToWireName(SubAppRole role) => role.ToString().ToLowerInvariant();
}
