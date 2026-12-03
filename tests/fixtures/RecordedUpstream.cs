using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Flock.Tests.Fixtures;

/// <summary>
/// Plays back recorded upstream registry answers. Unknown paths are 404, and any path can be
/// made to fail or to serve different bytes, to prove the gate never turns failure into an allow.
/// </summary>
public sealed class RecordedUpstream : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpRequestMessage, Task<HttpResponseMessage>>> _routes = new(StringComparer.Ordinal);

    public List<string> Requests { get; } = [];

    public static string Fixture(params string[] path) =>
        Path.Combine([AppContext.BaseDirectory, "fixtures", .. path]);

    /// <summary>The recorded npm registry: left-pad (15 versions), @types/node (3 versions) and esbuild (3 versions).</summary>
    public static RecordedUpstream Npm() => new RecordedUpstream()
        .Json("/left-pad", Fixture("npm", "left-pad.json"))
        .Json("/@types%2fnode", Fixture("npm", "types-node.json"))
        .Json("/esbuild", Fixture("npm", "esbuild.json"))
        .Bytes("/left-pad/-/left-pad-1.3.0.tgz", File.ReadAllBytes(Fixture("npm", "left-pad-1.3.0.tgz")));

    /// <summary>The sha512 integrity of the recorded left-pad 1.3.0 tarball, as npm records it.</summary>
    public const string LeftPad130Integrity = "sha512-XI5MPzVNApjAyhQzphX8BkmKsKUxD4LdyK24iZeQGinBN9yTQT3bFlCBy/aVx2HrNcqQGsdot8ghrjyrvMCoEA==";

    public RecordedUpstream Json(string path, string file) =>
        Route(path, () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(File.ReadAllText(file), System.Text.Encoding.UTF8, "application/json"),
        });

    public RecordedUpstream Bytes(string path, byte[] bytes) =>
        Route(path, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });

    public RecordedUpstream Status(string path, HttpStatusCode status) =>
        Route(path, () => new HttpResponseMessage(status) { Content = new StringContent("upstream says no") });

    public RecordedUpstream Throws(string path) =>
        Route(path, () => throw new HttpRequestException("connection refused"));

    public RecordedUpstream Route(string path, Func<HttpResponseMessage> respond)
    {
        _routes[path] = _ => Task.FromResult(respond());
        return this;
    }

    /// <summary>Answers from the request itself, for APIs that take a query in the body or query string.</summary>
    public RecordedUpstream Respond(string path, Func<HttpRequestMessage, Task<HttpResponseMessage>> respond)
    {
        _routes[path] = respond;
        return this;
    }

    /// <summary>
    /// The advisory feeds, played back from <c>fixtures/osv</c>: OSV's batch query and advisories,
    /// CISA's KEV catalog and FIRST's EPSS scores. See that folder's README: the records are synthetic.
    /// </summary>
    public static RecordedUpstream Advisories()
    {
        var affected = JsonNode.Parse(File.ReadAllText(Fixture("osv", "affected.json")))!.AsObject();
        var upstream = new RecordedUpstream()
            .Json(KevPath, Fixture("osv", "kev.json"))
            .Respond("/v1/querybatch", async request =>
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync())!;
                var results = new JsonArray();
                foreach (var query in body["queries"]!.AsArray())
                {
                    var key = $"{query!["package"]!["name"]}@{query["version"]}";
                    var ids = affected[key]?.AsArray().Select(id => (JsonNode)new JsonObject { ["id"] = id!.GetValue<string>(), ["modified"] = "2026-11-30T12:00:00Z" }).ToArray() ?? [];
                    results.Add(ids.Length == 0 ? new JsonObject() : new JsonObject { ["vulns"] = new JsonArray(ids) });
                }

                return Ok(new JsonObject { ["results"] = results });
            })
            .Respond("/data/v1/epss", request =>
            {
                var wanted = Uri.UnescapeDataString(request.RequestUri!.Query.Replace("?cve=", string.Empty, StringComparison.Ordinal)).Split(',');
                var all = JsonNode.Parse(File.ReadAllText(Fixture("osv", "epss.json")))!.AsObject();
                var rows = all["data"]!.AsArray().Where(r => wanted.Contains(r!["cve"]!.GetValue<string>())).Select(r => r!.DeepClone()).ToArray();
                all["data"] = new JsonArray(rows);
                all["total"] = rows.Length;
                return Task.FromResult(Ok(all));
            });
        foreach (var file in Directory.GetFiles(Fixture("osv", "vulns"), "*.json"))
        {
            upstream.Json($"/v1/vulns/{Path.GetFileNameWithoutExtension(file)}", file);
        }

        return upstream;
    }

    /// <summary>Where the KEV catalog lives on cisa.gov.</summary>
    public const string KevPath = "/sites/default/files/feeds/known_exploited_vulnerabilities.json";

    private static HttpResponseMessage Ok(JsonNode body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };

    public static string Sha512(byte[] bytes) => "sha512-" + Convert.ToBase64String(SHA512.HashData(bytes));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        lock (Requests)
        {
            Requests.Add(path);
        }

        return _routes.TryGetValue(path, out var respond)
            ? respond(request)
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":\"Not found\"}") });
    }
}
