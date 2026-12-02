using FluentAssertions;
using Portal.Core.Data;

namespace Portal.Core.Tests.Data;

/// <summary>
/// The Postgres connection-string resolution contract (P6M deployment
/// standard, Backing Services): on the platform the CNPG grant injects
/// <c>PORTAL_*</c> environment variables and the application assembles the
/// connection string itself; locally the injected variables are absent and
/// the conventional <c>ConnectionStrings:Portal</c> fallback decides. Pure
/// function over the five raw values — no host, no database, no DI.
/// </summary>
public class PortalConnectionStringTests
{
    private const string Fallback =
        "Host=localhost;Port=5432;Database=gts_portal;Username=portal;Password=portal-dev";

    [Fact]
    public void Injected_environment_is_assembled_into_the_full_npgsql_connection_string()
    {
        // Act
        var resolved = PortalConnectionString.Resolve(
            host: "portal-db.rw.cnpg.svc", port: "5432", database: "gts_portal",
            username: "portal", password: "generated-secret", fallback: Fallback);

        // Assert — every part lands in its Npgsql keyword, in a stable order
        // so a log-redacted diff of two environments reads cleanly.
        resolved.Should().Be(
            "Host=portal-db.rw.cnpg.svc;Port=5432;Database=gts_portal;" +
            "Username=portal;Password=generated-secret");
    }

    [Fact]
    public void Port_defaults_to_5432_when_the_injection_omits_it()
    {
        var resolved = PortalConnectionString.Resolve(
            host: "portal-db", port: null, database: "gts_portal",
            username: "portal", password: "s3cret", fallback: Fallback);

        resolved.Should().Contain("Port=5432");
        resolved.Should().NotContain("Port=null");
    }

    [Fact]
    public void Injected_environment_wins_over_the_configured_fallback()
    {
        var resolved = PortalConnectionString.Resolve(
            host: "portal-db", port: "5432", database: "gts_portal",
            username: "portal", password: "s3cret", fallback: Fallback);

        resolved.Should().NotContain("localhost");
        resolved.Should().NotContain("portal-dev");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Absent_host_falls_back_to_the_configured_connection_string_verbatim(string? host)
    {
        // PORTAL_PORT alone (no host) means no injection happened at all —
        // the fallback decides regardless of the other values.
        var resolved = PortalConnectionString.Resolve(
            host: host, port: "5432", database: "gts_portal",
            username: "portal", password: "s3cret", fallback: Fallback);

        resolved.Should().Be(Fallback);
    }

    [Fact]
    public void Null_fallback_with_no_injection_stays_null_so_the_host_uses_its_current_no_string_posture()
    {
        var resolved = PortalConnectionString.Resolve(
            host: null, port: null, database: null, username: null, password: null, fallback: null);

        resolved.Should().BeNull();
    }

    [Theory]
    [InlineData(null, "s3cret", "portal")]
    [InlineData("gts_portal", null, "portal")]
    [InlineData("gts_portal", "s3cret", null)]
    [InlineData("", "", "")]
    public void Partial_injection_fails_loudly_instead_of_connecting_with_broken_credentials(
        string? database, string? username, string? password)
    {
        var act = () => PortalConnectionString.Resolve(
            host: "portal-db", port: "5432", database: database,
            username: username, password: password, fallback: Fallback);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*incomplete*");
    }

    [Theory]
    [InlineData(null, "s3cret", "portal", "PORTAL_DBNAME")]
    [InlineData("gts_portal", null, "portal", "PORTAL_USERNAME")]
    [InlineData("gts_portal", "s3cret", null, "PORTAL_PASSWORD")]
    [InlineData("", "", "", "PORTAL_DBNAME, PORTAL_USERNAME, PORTAL_PASSWORD")]
    public void The_partial_injection_message_names_exactly_which_variables_are_missing(
        string? database, string? username, string? password, string expectedMissing)
    {
        // The operator fixing a mis-keyed deployment must not guess which of
        // the three variables is absent: the message names the missing ones
        // (variable NAMES only — values are never interpolated).
        var act = () => PortalConnectionString.Resolve(
            host: "portal-db", port: "5432", database: database,
            username: username, password: password, fallback: Fallback);

        var message = act.Should().Throw<InvalidOperationException>().Which.Message;

        message.Should().Contain(expectedMissing);
        foreach (var name in new[] { "PORTAL_DBNAME", "PORTAL_USERNAME", "PORTAL_PASSWORD" })
        {
            if (!expectedMissing.Contains(name))
            {
                message.Should().NotContain(name,
                    "the message must name exactly the variables that are missing");
            }
        }
    }

    [Theory]
    [InlineData("not-a-port")]
    [InlineData("0")]
    [InlineData("70000")]
    public void Malformed_injected_port_fails_loudly_at_startup(string? port)
    {
        var act = () => PortalConnectionString.Resolve(
            host: "portal-db", port: port, database: "gts_portal",
            username: "portal", password: "s3cret", fallback: Fallback);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*PORTAL_PORT*");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Absent_or_blank_injected_port_defaults_to_5432(string? port)
    {
        var resolved = PortalConnectionString.Resolve(
            host: "portal-db", port: port, database: "gts_portal",
            username: "portal", password: "s3cret", fallback: Fallback);

        resolved.Should().Contain("Port=5432");
    }

    [Theory]
    [InlineData("1")]
    [InlineData("65535")]
    public void Boundary_ports_are_accepted(string port)
    {
        var resolved = PortalConnectionString.Resolve(
            host: "portal-db", port: port, database: "gts_portal",
            username: "portal", password: "s3cret", fallback: Fallback);

        resolved.Should().Contain($"Port={port}");
    }

    [Fact]
    public void Password_with_semicolon_is_quoted_so_it_parses_as_one_value()
    {
        var resolved = PortalConnectionString.Resolve(
            host: "portal-db", port: "5432", database: "gts_portal",
            username: "portal", password: "ge;ner=ated", fallback: Fallback);

        // Round-trip through the BCL's connection-string parser (the same
        // quoting rules Npgsql's builder follows): the quoted value must come
        // back as ONE password, not a mangled pair of keywords.
        var parsed = new System.Data.Common.DbConnectionStringBuilder
        {
            ConnectionString = resolved!,
        };

        parsed["Password"].Should().Be("ge;ner=ated");
        parsed["Host"].Should().Be("portal-db");
        parsed.ContainsKey("ner").Should().BeFalse("the semicolon must stay inside the quoted value");
    }

    [Fact]
    public void Embedded_double_quote_in_password_survives_a_parser_round_trip()
    {
        var resolved = PortalConnectionString.Resolve(
            host: "portal-db", port: "5432", database: "gts_portal",
            username: "portal", password: "pa\"ss", fallback: Fallback);

        var parsed = new System.Data.Common.DbConnectionStringBuilder
        {
            ConnectionString = resolved!,
        };

        parsed["Password"].Should().Be("pa\"ss");
    }

    [Theory]
    [InlineData("\tpass\t")]
    [InlineData("pa\u0001ss")]
    [InlineData("pa\u001Bss")]
    [InlineData("pa\nss")]
    public void Whitespace_and_control_characters_are_quoted_so_the_value_round_trips(string password)
    {
        // Observed BCL parser behavior on the target runtime (.NET 8): an
        // UNQUOTED value with leading/trailing whitespace arrives TRIMMED
        // ("\tpass\t" parses as "pass" — the credential silently changes),
        // and an unquoted value carrying a control character makes the
        // parser REJECT the string outright. Quoting must preserve the
        // exact value.
        var resolved = PortalConnectionString.Resolve(
            host: "portal-db", port: "5432", database: "gts_portal",
            username: "portal", password: password, fallback: Fallback);

        var parsed = new System.Data.Common.DbConnectionStringBuilder
        {
            ConnectionString = resolved!,
        };

        parsed["Password"].Should().Be(password);
    }

    [Fact]
    public void Plain_values_stay_unquoted()
    {
        var resolved = PortalConnectionString.Resolve(
            host: "portal-db.rw.cnpg.svc", port: "5432", database: "gts_portal",
            username: "portal_owner", password: "abcd1234EF", fallback: null);

        resolved.Should().Be(
            "Host=portal-db.rw.cnpg.svc;Port=5432;Database=gts_portal;" +
            "Username=portal_owner;Password=abcd1234EF");
    }

    [Fact]
    public void The_resource_name_the_manifest_must_request_is_portal()
    {
        // The {RESOURCENAME}_{TOKEN} rule: resourceName "portal" produces the
        // PORTAL_* prefix the resolver reads. Pinning the constant keeps a
        // future rename from drifting silently away from Phase 2's manifest.
        PortalConnectionString.ResourceName.Should().Be("portal");
    }
}
