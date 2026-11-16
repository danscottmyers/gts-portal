using System.Text.Json;

namespace Portal.Modules.Weather.Tests;

/// <summary>
/// Loads the NWS fixture JSONs from resources embedded in the test assembly
/// (<c>EmbeddedResource</c> in the csproj). Embedding sidesteps build-output
/// path guessing: the resource name is stable no matter where the test
/// project's bin folder lands.
/// </summary>
internal static class NwsFixtures
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Raw JSON of a fixture, e.g. <c>Load("nws-hourly.json")</c>.</summary>
    public static string Load(string name)
    {
        var resourceName = $"{typeof(NwsFixtures).Namespace}.Fixtures.{name}";
        using var stream = typeof(NwsFixtures).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded fixture '{resourceName}' is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Fixture JSON deserialized to the given wire type.</summary>
    public static T Deserialize<T>(string name)
        where T : notnull
    {
        var value = JsonSerializer.Deserialize<T>(Load(name), Json);
        return value ?? throw new InvalidOperationException($"Fixture '{name}' deserialized to null.");
    }
}
