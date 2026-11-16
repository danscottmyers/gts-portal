using System.Net;
using System.Text;
using Portal.Modules.Weather.Tests;

namespace Portal.Api.Tests.Integration;

/// <summary>
/// Shared response factory for the stub handlers — neutral ground so neither
/// stub owns a helper the other needs.
/// </summary>
internal static class StubResponse
{
    public static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };
}

/// <summary>
/// Primary-handler stub for the NWS named client: answers from the recorded
/// fixture JSONs by URL shape (the same payloads the module's mapping tests
/// pin against), and can be re-scripted mid-test to simulate an upstream
/// outage. Counts every request so tests can assert cache behavior by the
/// ABSENCE of upstream traffic.
/// </summary>
public sealed class NwsStubHandler : HttpMessageHandler
{
    private Func<HttpRequestMessage, HttpResponseMessage> _respond = RespondWithFixtures;

    public int Calls { get; private set; }

    public List<string> RequestUrls { get; } = [];

    /// <summary>Replaces the responder (e.g. with a persistent 500 to force
    /// the stale-cache path after a successful priming call).</summary>
    public void RespondWith(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        _respond = responder;

    /// <summary>Restores the fixture responder — the recovery half of an
    /// outage scenario.</summary>
    public void UseFixtures() => _respond = RespondWithFixtures;

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++;
        RequestUrls.Add(request.RequestUri!.ToString());
        return Task.FromResult(_respond(request));
    }

    private static HttpResponseMessage RespondWithFixtures(HttpRequestMessage request)
    {
        var path = request.RequestUri!.PathAndQuery;
        var json = path.Contains("/alerts/active")
            ? NwsFixtures.Load("nws-alerts.json")
            : path.Contains("/points/")
                ? NwsFixtures.Load("nws-points.json")
                : path.Contains("/forecast/hourly")
                    ? NwsFixtures.Load("nws-hourly.json")
                    : NwsFixtures.Load("nws-forecast12h.json");
        return StubResponse.Ok(json);
    }
}

/// <summary>
/// Primary-handler stub for the census-geocoder named client: answers from
/// the recorded Census Geocoder fixture, re-scriptable the same way.
/// </summary>
public sealed class GeocoderStubHandler : HttpMessageHandler
{
    private Func<HttpRequestMessage, HttpResponseMessage> _respond =
        _ => StubResponse.Ok(NwsFixtures.Load("census-geocoder.json"));

    public int Calls { get; private set; }

    public List<string> RequestUrls { get; } = [];

    public void RespondWith(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        _respond = responder;

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++;
        RequestUrls.Add(request.RequestUri!.ToString());
        return Task.FromResult(_respond(request));
    }
}
