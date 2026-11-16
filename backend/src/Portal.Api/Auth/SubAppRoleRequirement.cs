using Microsoft.AspNetCore.Authorization;
using Portal.Core.Domain;

namespace Portal.Api.Auth;

/// <summary>
/// Requirement carried by the per-sub-app role policy (design.md §6): the
/// caller must hold at least <see cref="MinimumRole"/> on
/// <see cref="SubAppKey"/>, resolved through <see cref="IRoleResolver"/> by
/// <see cref="SubAppRoleHandler"/>. Implemented by
/// <see cref="RequireSubAppRoleAttribute"/> as well, so the declarative
/// attribute form and the imperative requirement are enforced by the one
/// handler.
/// </summary>
public interface ISubAppRoleRequirement : IAuthorizationRequirement
{
    /// <summary>Registry key of the sub-app, e.g. "weather".</summary>
    string SubAppKey { get; }

    /// <summary>Minimum role the caller must hold on the sub-app.</summary>
    SubAppRole MinimumRole { get; }
}

/// <summary>
/// The imperative form of the per-sub-app role requirement. A blank
/// sub-app key or a None/unknown minimum role is a wiring bug, rejected at
/// construction (the same loud-guard posture <see cref="IRoleResolver"/>
/// takes on blank inputs) instead of failing per request with a 500.
/// </summary>
public sealed record SubAppRoleRequirement : ISubAppRoleRequirement
{
    public SubAppRoleRequirement(string subAppKey, SubAppRole minimumRole)
    {
        if (string.IsNullOrWhiteSpace(subAppKey))
        {
            throw new ArgumentException("The sub-app registry key is required.", nameof(subAppKey));
        }

        if (minimumRole is SubAppRole.None or > SubAppRole.Admin)
        {
            throw new ArgumentException(
                "The minimum role must be Viewer, Contributor or Admin.", nameof(minimumRole));
        }

        SubAppKey = subAppKey;
        MinimumRole = minimumRole;
    }

    /// <inheritdoc cref="ISubAppRoleRequirement.SubAppKey"/>
    public string SubAppKey { get; }

    /// <inheritdoc cref="ISubAppRoleRequirement.MinimumRole"/>
    public SubAppRole MinimumRole { get; }
}
