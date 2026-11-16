namespace Portal.Api.Auth;

/// <summary>
/// Error codes the authentication/authorization layer answers with
/// (design.md §9). Stable wire contract — the SPA switches on these.
/// </summary>
public static class AuthErrorCodes
{
    /// <summary>401 — no token was presented, or the token failed validation.</summary>
    public const string Unauthenticated = "AUTH_UNAUTHENTICATED";

    /// <summary>403 — authenticated, but the authorization policy requires a role the caller does not hold.</summary>
    public const string PermissionDenied = "AUTH_PERMISSION_DENIED";
}

/// <summary>
/// The Ashley error-handling standard's safe customer messages for auth
/// outcomes — the only texts a client ever sees for 401/403; token
/// validation details never reach the wire.
/// </summary>
public static class AuthErrorMessages
{
    /// <summary>The standard's 401 (Unauthorized) message.</summary>
    public const string Unauthenticated = "Please check your login credentials and try again.";

    /// <summary>The standard's 403 (Forbidden) message.</summary>
    public const string PermissionDenied = "You don't have permission to access this.";
}
