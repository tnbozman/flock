using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Flock.Maintenance;

/// <summary>
/// Upstream change tracking. Asks each registry today for what flock's fixtures recorded, and compares the
/// shape of the answers: which fields exist, not their values. A field that disappears is what breaks a
/// provider before anyone notices; a new one may be a new protocol feature worth adopting.
/// </summary>
/// <param name="handler">Reaches the registries: the live ones, or recorded ones in tests.</param>
/// <param name="fixtures">The <c>tests/fixtures</c> folder.</param>
public sealed class UpstreamDrift(HttpMessageHandler handler, string fixtures)
{
    /// <summary>A recorded answer and where it came from.</summary>
    /// <param name="Ecosystem">The provider that reads it.</param>
    /// <param name="Fixture">The file under <c>tests/fixtures</c>.</param>
    /// <param name="Url">Where the registry serves it today.</param>
    /// <param name="Maps">Objects keyed by version, tag or similar, whose keys come and go and aren't shape.</param>
    /// <param name="Accept">The media type the provider asks for.</param>
    public sealed record Target(string Ecosystem, string Fixture, Uri Url, IReadOnlySet<string> Maps, string Accept = "application/json");

    public static readonly IReadOnlyList<Target> Targets =
    [
        new("npm", "npm/left-pad.json", new("https://registry.npmjs.org/left-pad"), new HashSet<string>(StringComparer.Ordinal) { "versions", "time", "dist-tags", "users" }),
        new("pypi", "pypi/six.json", new("https://pypi.org/simple/six/"), new HashSet<string>(StringComparer.Ordinal), "application/vnd.pypi.simple.v1+json"),
        new("nuget", "nuget/microsoft.bcl.hashcode.registration.json", new("https://api.nuget.org/v3/registration5-gz-semver2/microsoft.bcl.hashcode/index.json"), new HashSet<string>(StringComparer.Ordinal)),
        new("nuget", "nuget/catalog.microsoft.bcl.hashcode.6.0.0.json", new("https://api.nuget.org/v3/catalog0/data/2026.04.10.00.25.46/microsoft.bcl.hashcode.6.0.0.json"), new HashSet<string>(StringComparer.Ordinal)),
    ];

    public async Task<IReadOnlyList<DriftResult>> RunAsync(CancellationToken cancellationToken)
    {
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromMinutes(1) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("flock-maintenance/1.0 (+https://github.com/tnbozman/flock)");
        var results = new List<DriftResult>();
        foreach (var target in Targets)
        {
            var recorded = Shape(JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(fixtures, target.Fixture), cancellationToken))!, target.Maps);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, target.Url);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(target.Accept));
                using var response = await client.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    results.Add(new(target.Ecosystem, target.Fixture, target.Url.ToString(), [], []) { Error = $"{(int)response.StatusCode} {response.ReasonPhrase}" });
                    continue;
                }

                var live = Shape(JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))!, target.Maps);
                var (removed, added) = Compare(recorded, live);
                results.Add(new(target.Ecosystem, target.Fixture, target.Url.ToString(), removed, added));
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                results.Add(new(target.Ecosystem, target.Fixture, target.Url.ToString(), [], []) { Error = $"{e.GetType().Name}: {e.Message}" });
            }
        }

        return results;
    }

    /// <summary>What <paramref name="recorded"/> has that <paramref name="live"/> lost, and what <paramref name="live"/> gained.</summary>
    public static (IReadOnlyList<string> Removed, IReadOnlyList<string> Added) Compare(IReadOnlySet<string> recorded, IReadOnlySet<string> live) =>
        ([.. recorded.Except(live).Order(StringComparer.Ordinal)], [.. live.Except(recorded).Order(StringComparer.Ordinal)]);

    /// <summary>
    /// Every field path in a JSON document. Array items share one path (<c>files[].url</c>); keys of the
    /// <paramref name="maps"/> objects, and keys that look like versions or digests anywhere, become <c>*</c>.
    /// </summary>
    public static IReadOnlySet<string> Shape(JsonNode document, IReadOnlySet<string> maps)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        Walk(document, string.Empty, isMap: false, maps, paths);
        return paths;
    }

    private static void Walk(JsonNode? node, string path, bool isMap, IReadOnlySet<string> maps, HashSet<string> paths)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    var name = isMap || LooksDynamic(key) ? "*" : key;
                    var child = path.Length == 0 ? name : $"{path}.{name}";
                    paths.Add(child);
                    Walk(value, child, maps.Contains(key) && !isMap, maps, paths);
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    Walk(item, path + "[]", isMap: false, maps, paths);
                }

                break;
        }
    }

    private static bool LooksDynamic(string key) =>
        key.Length > 0 && (char.IsAsciiDigit(key[0]) || key.StartsWith("sha256:", StringComparison.Ordinal));
}
