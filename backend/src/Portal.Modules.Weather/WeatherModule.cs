using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Portal.Modules.Weather.Nws;
using Portal.Modules.Weather.Time;

namespace Portal.Modules.Weather;

/// <summary>
/// The weather module's single wiring surface (design.md §5: modules expose
/// <c>Add{X}Module()</c>; the host maps the endpoints but knows nothing about
/// NWS internals). Registers the options (bound from the
/// <see cref="WeatherOptions.SectionName"/> section and validated at host
/// start — a missing <c>Weather:NwsUserAgent</c> fails the boot), the clock,
/// the cache and the two typed HttpClients with their resilience chains.
/// </summary>
public static class WeatherModule
{
    public static IServiceCollection AddWeatherModule(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<WeatherOptions>()
            .Bind(configuration.GetSection(WeatherOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddMemoryCache();
        services.AddSingleton<IClock>(SystemClock.Instance);
        services.AddScoped<WeatherService>();

        services.AddHttpClient<NwsClient>(NwsClient.HttpClientName)
            .AddResilience();

        services.AddHttpClient<CensusGeocoderClient>(CensusGeocoderClient.HttpClientName)
            .AddGeocoderResilience();

        return services;
    }
}
