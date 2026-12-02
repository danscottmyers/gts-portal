namespace Portal.Core.Data;

/// <summary>
/// Assembles the portal's Postgres connection string for the two hosting
/// modes the deployment standard defines (Ashley Deployment Standards v2.1.2,
/// Backing Services):
///
/// <list type="bullet">
/// <item><description><b>Platform (P6M, CNPG)</b> — the platform provisions
/// the Postgres resource (<c>resourceRequirements</c>, <c>resourceName:
/// portal</c>) and INJECTS the connection details as
/// <c>{RESOURCENAME}_{TOKEN}</c> environment variables
/// (<c>PORTAL_HOST</c>, <c>PORTAL_PORT</c>, <c>PORTAL_DBNAME</c>,
/// <c>PORTAL_USERNAME</c>, <c>PORTAL_PASSWORD</c>). The application assembles
/// the string itself; connection details are never hand-configured in a
/// manifest, an env file or <c>spec.config</c>.</description></item>
/// <item><description><b>Local (compose/dev)</b> — the injected variables are
/// absent and the conventional <c>ConnectionStrings:Portal</c> configuration
/// key supplies the connection string unchanged.</description></item>
/// </list>
///
/// The resolution is a pure static function over the five raw values plus the
/// fallback (host present wins; the fallback is returned verbatim otherwise),
/// so Portal.Core.Tests can pin every branch without a host or a database.
/// A partial injection is a deployment bug: when <c>PORTAL_HOST</c> is set
/// the remaining required parts must exist too, and the failure is LOUD at
/// startup (the repo's fail-fast posture) rather than a mis-keyed connection
/// discovered at first request.
/// </summary>
public static class PortalConnectionString
{
    /// <summary>The env-var prefix the P6M <c>resourceName</c> drives. The
    /// manifest must request the resource under exactly this name so the
    /// injected variables match the ones read here (decision log,
    /// 2026-12-01).</summary>
    public const string ResourceName = "portal";

    /// <summary>Npgsql's default port — used when <c>PORTAL_PORT</c> is not
    /// injected (the platform always injects it; the default keeps a
    /// hand-assembled local override honest).</summary>
    public const int DefaultPort = 5432;

    /// <summary>
    /// Resolves the connection string: the CNPG-injected parts when
    /// <paramref name="host"/> is present (assembled, with the platform's
    /// <c>PORTAL_PORT</c> optional at <see cref="DefaultPort"/>), otherwise
    /// <paramref name="fallback"/> verbatim (which may be null — the caller
    /// keeps today's behavior of failing at first database use).
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="host"/> is set but <paramref name="database"/>,
    /// <paramref name="username"/> or <paramref name="password"/> is missing
    /// or blank (a partial CNPG injection), or <paramref name="port"/> is
    /// present but not a valid port number.
    /// </exception>
    public static string? Resolve(
        string? host,
        string? port,
        string? database,
        string? username,
        string? password,
        string? fallback)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            // No backing-service injection in play (local dev, unit tests):
            // the conventional config key decides, exactly as before.
            return fallback;
        }

        var missing = new List<string>(3);
        if (string.IsNullOrWhiteSpace(database))
        {
            missing.Add(DatabaseVariableEnv);
        }

        if (string.IsNullOrWhiteSpace(username))
        {
            missing.Add(UsernameVariableEnv);
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            missing.Add(PasswordVariableEnv);
        }

        if (missing.Count > 0)
        {
            // The variable NAMES only (constants, never the values) - an
            // operator fixing a mis-keyed deployment must not guess which
            // of the three is absent.
            throw new InvalidOperationException(
                $"The Postgres backing-service environment is incomplete: {HostVariableEnv} is set, " +
                $"but {string.Join(", ", missing)} must be injected too. " +
                "Connection details arrive from the platform (resourceRequirements, resourceName: " +
                $"{ResourceName}); they are never hand-configured.");
        }

        var portNumber = DefaultPort;
        if (!string.IsNullOrWhiteSpace(port))
        {
            if (!int.TryParse(port, out var parsed) || parsed is < 1 or > 65535)
            {
                throw new InvalidOperationException(
                    $"The injected {PortVariableEnv} value '{port}' is not a valid port number.");
            }

            portNumber = parsed;
        }

        // The missing-check above guarantees all three non-blank; the
        // compiler cannot follow it through the list build, hence the
        // null-forgiving operator (never reached with a blank value).
        return $"Host={Escape(host)};Port={portNumber};Database={Escape(database!)};" +
               $"Username={Escape(username!)};Password={Escape(password!)}";
    }

    /// <summary>Env-var names the platform injects for the portal resource —
    /// named once here so Program's reads and this doc comment cannot drift.</summary>
    public const string HostVariableEnv = "PORTAL_HOST";
    public const string PortVariableEnv = "PORTAL_PORT";
    public const string DatabaseVariableEnv = "PORTAL_DBNAME";
    public const string UsernameVariableEnv = "PORTAL_USERNAME";
    public const string PasswordVariableEnv = "PORTAL_PASSWORD";

    /// <summary>
    /// Quotes a connection-string value the way Npgsql's builder expects when
    /// the value could otherwise break the key=value pairs: a generated CNPG
    /// password may carry characters that change or break parsing, and a raw
    /// splice would silently change the parsed credentials. Quoting happens
    /// when the value has leading/trailing whitespace of any kind (the BCL
    /// parser TRIMS it off an unquoted value — <c>"\tpass\t"</c> would arrive
    /// as <c>pass</c>), contains any control character (tab, newline, and the
    /// like — an unquoted control character makes the BCL parser REJECT the
    /// string outright), or contains <c>;</c>, quotes, <c>=</c> or parens —
    /// then quote with double quotes and double any embedded double quote.
    /// Round-trips are pinned through the BCL connection-string parser (the
    /// rules Npgsql follows) in PortalConnectionStringTests.
    /// </summary>
    internal static string Escape(string value)
    {
        var needsQuoting = value.Trim() != value || // leading/trailing whitespace, any kind
                           value.Any(char.IsControl) ||
                           value.Contains(';') || value.Contains('\'') || value.Contains('"') ||
                           value.Contains('=') || value.Contains('(') || value.Contains(')');

        if (!needsQuoting)
        {
            return value;
        }

        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
