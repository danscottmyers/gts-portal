using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Portal.Api.Tests.Auth;

/// <summary>
/// Header-driven authentication for the success-path smoke (no Docker, no
/// Keycloak): a request carrying <see cref="UserSubHeader"/> is authenticated
/// with raw "sub"/"preferred_username" claims — exactly the claim shape the
/// JWT bearer pipeline produces with MapInboundClaims=false. Requests
/// without the header fail authentication and fall through to the default
/// challenge. Only installed by the authenticated test factory; the
/// anonymous factory keeps Program's real JwtBearer scheme as the default.
/// </summary>
public sealed class TestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "TestScheme";
    public const string UserSubHeader = "X-Test-UserSub";
    public const string UsernameHeader = "X-Test-Username";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var sub = Request.Headers[UserSubHeader].ToString();
        if (string.IsNullOrWhiteSpace(sub))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim> { new("sub", sub) };
        var username = Request.Headers[UsernameHeader].ToString();
        if (!string.IsNullOrWhiteSpace(username))
        {
            claims.Add(new Claim("preferred_username", username));
        }

        var ticket = new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)),
            SchemeName);

        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
