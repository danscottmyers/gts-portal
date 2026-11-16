using Portal.Core.Domain;

namespace Portal.Api.Auth;

/// <summary>
/// Declarative form of the per-sub-app role requirement — the attribute twin
/// of <see cref="SubAppRoleRequirement"/>, so endpoints can be annotated
/// (and metadata consumers can inspect) the same rule the policy enforces:
/// <c>[RequireSubAppRole("weather", SubAppRole.Viewer)]</c>. Validation and
/// semantics live entirely in the requirement; the attribute forwards to it,
/// and <see cref="SubAppRoleHandler"/> enforces either form because both
/// implement <see cref="ISubAppRoleRequirement"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireSubAppRoleAttribute(string subAppKey, SubAppRole minimumRole)
    : Attribute, ISubAppRoleRequirement
{
    private readonly SubAppRoleRequirement _requirement = new(subAppKey, minimumRole);

    /// <inheritdoc cref="ISubAppRoleRequirement.SubAppKey"/>
    public string SubAppKey => _requirement.SubAppKey;

    /// <inheritdoc cref="ISubAppRoleRequirement.MinimumRole"/>
    public SubAppRole MinimumRole => _requirement.MinimumRole;
}
