using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Modules.Advisories.Contracts;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Advisories.Integration;

/// <summary>
/// The OSV API (https://google.github.io/osv.dev/api/): one batch query for which advisories affect
/// the versions, then each advisory's details. OSV covers GitHub's advisory database, the
/// ecosystems' own databases, and OpenSSF's malicious-packages reports (the <c>MAL-</c> ids).
/// </summary>
internal sealed class OsvDatabase(IHttpClientFactory clients, IOptions<AdvisoriesOptions> options) : IVulnerabilityDatabase
{
    public const string HttpClientName = "flock-advisories-osv";
    private const int BatchSize = 1000;
    private const int Concurrency = 8;

    /// <summary>flock's ecosystem names (package-URL types) and OSV's.</summary>
    private static readonly Dictionary<string, string> Ecosystems = new(StringComparer.OrdinalIgnoreCase)
    {
        ["npm"] = "npm",
        ["pypi"] = "PyPI",
        ["nuget"] = "NuGet",
        ["maven"] = "Maven",
        ["golang"] = "Go",
        ["cargo"] = "crates.io",
        ["gem"] = "RubyGems",
        ["composer"] = "Packagist",
    };

    public async Task<IReadOnlyDictionary<AdvisoryQuery, IReadOnlyList<Vulnerability>>> QueryAsync(
        string ecosystem, IReadOnlyList<AdvisoryQuery> versions, CancellationToken cancellationToken)
    {
        if (!Ecosystems.TryGetValue(ecosystem, out var osvEcosystem))
        {
            throw new AdvisorySourceException($"OSV has no ecosystem for '{ecosystem}', so its versions can't be checked.");
        }

        var distinct = versions.Distinct().ToList();
        var ids = new Dictionary<AdvisoryQuery, List<string>>();
        foreach (var batch in distinct.Chunk(BatchSize))
        {
            var body = new JsonObject
            {
                ["queries"] = new JsonArray([.. batch.Select(v => Query(osvEcosystem, v))]),
            };
            var answer = await PostAsync("v1/querybatch", body, cancellationToken);
            var results = answer["results"] as JsonArray;
            if (results is null || results.Count != batch.Length)
            {
                throw new AdvisorySourceException("OSV answered a batch query with the wrong number of results.");
            }

            for (var i = 0; i < batch.Length; i++)
            {
                var found = IdsIn(results[i]);
                if (results[i]?["next_page_token"] is JsonValue token && token.TryGetValue<string>(out var next))
                {
                    found.AddRange(await MoreAsync(osvEcosystem, batch[i], next, cancellationToken));
                }

                ids[batch[i]] = found;
            }
        }

        var details = new ConcurrentDictionary<string, JsonObject>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(
            ids.Values.SelectMany(i => i).Distinct(StringComparer.Ordinal),
            new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = cancellationToken },
            async (id, token) => details[id] = await GetAsync($"v1/vulns/{Uri.EscapeDataString(id)}", token));

        return ids.ToDictionary(
            i => i.Key,
            i => (IReadOnlyList<Vulnerability>)[.. i.Value.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(id => Read(details[id], OsvName(osvEcosystem, i.Key.Name)))]);
    }

    private async Task<List<string>> MoreAsync(string osvEcosystem, AdvisoryQuery version, string pageToken, CancellationToken cancellationToken)
    {
        var found = new List<string>();
        string? token = pageToken;
        while (token is not null)
        {
            var query = Query(osvEcosystem, version);
            query["page_token"] = token;
            var page = await PostAsync("v1/query", query, cancellationToken);
            found.AddRange(IdsIn(page));
            token = page["next_page_token"] is JsonValue next && next.TryGetValue<string>(out var value) && value.Length > 0 ? value : null;
        }

        return found;
    }

    private static JsonObject Query(string osvEcosystem, AdvisoryQuery version) => new()
    {
        ["package"] = new JsonObject { ["name"] = OsvName(osvEcosystem, version.Name), ["ecosystem"] = osvEcosystem },
        ["version"] = version.Version,
    };

    /// <summary>
    /// The package's name as OSV writes it. flock names Maven artifacts as their package URL does,
    /// <c>group/artifact</c>; OSV writes <c>group:artifact</c>.
    /// </summary>
    internal static string OsvName(string osvEcosystem, string name) =>
        osvEcosystem == "Maven" ? name.Replace('/', ':') : name;

    private static List<string> IdsIn(JsonNode? result) =>
        (result?["vulns"] as JsonArray ?? [])
            .Select(v => v?["id"] is JsonValue id && id.TryGetValue<string>(out var value) ? value : null)
            .OfType<string>()
            .ToList();

    /// <summary>Reads one OSV record. Severity comes from the database's own rating first, then from a CVSS v3 vector.</summary>
    internal static Vulnerability Read(JsonObject osv, string packageName)
    {
        var id = osv["id"]?.GetValue<string>() ?? throw new AdvisorySourceException("OSV returned an advisory without an id.");
        var aliases = (osv["aliases"] as JsonArray ?? []).Select(a => a?.GetValue<string>()).OfType<string>().ToList();
        var summary = Text(osv["summary"]) ?? FirstLine(Text(osv["details"])) ?? id;
        var affected = (osv["affected"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Where(a => string.Equals(Text(a["package"]?["name"]), packageName, StringComparison.Ordinal))
            .ToList();

        var severity = Rating(Text(osv["database_specific"]?["severity"]))
            ?? affected.Select(a => Rating(Text(a["ecosystem_specific"]?["severity"]) ?? Text(a["database_specific"]?["severity"]))).FirstOrDefault(r => r is not null)
            ?? (osv["severity"] as JsonArray ?? [])
                .Select(s => Text(s?["score"]))
                .Select(Cvss.Severity)
                .Where(r => r != AdvisorySeverity.Unknown)
                .Select(r => (AdvisorySeverity?)r)
                .Max()
            ?? AdvisorySeverity.Unknown;

        var fixedIn = affected
            .SelectMany(a => a["ranges"] as JsonArray ?? [])
            .SelectMany(r => r?["events"] as JsonArray ?? [])
            .Select(e => Text(e?["fixed"]))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return new Vulnerability(id, aliases, summary.Length > 300 ? summary[..297] + "..." : summary, severity, fixedIn);
    }

    private static AdvisorySeverity? Rating(string? value) => value?.ToUpperInvariant() switch
    {
        "LOW" => AdvisorySeverity.Low,
        "MODERATE" or "MEDIUM" => AdvisorySeverity.Moderate,
        "HIGH" => AdvisorySeverity.High,
        "CRITICAL" => AdvisorySeverity.Critical,
        _ => null,
    };

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static string? FirstLine(string? text) => text?.Split('\n', 2)[0].Trim();

    private async Task<JsonObject> PostAsync(string path, JsonObject body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        return await SendAsync(request, cancellationToken);
    }

    private async Task<JsonObject> GetAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await SendAsync(request, cancellationToken);
    }

    private async Task<JsonObject> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(options.Value.Timeout);
            using var response = await clients.CreateClient(HttpClientName).SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new AdvisorySourceException($"OSV answered {(int)response.StatusCode} for {request.RequestUri}.");
            }

            return await JsonNode.ParseAsync(await response.Content.ReadAsStreamAsync(timeout.Token), cancellationToken: timeout.Token) as JsonObject
                ?? throw new AdvisorySourceException($"OSV's answer for {request.RequestUri} isn't a JSON object.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new AdvisorySourceException($"OSV didn't give a usable answer for {request.RequestUri}.", ex);
        }
    }
}
