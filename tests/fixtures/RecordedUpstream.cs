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

    /// <summary>The recorded Python Package Index: six (4 releases) and requests (3, one yanked), and six 1.17.0's wheel.</summary>
    public static RecordedUpstream PyPI() => new RecordedUpstream()
        .Json("/simple/six/", Fixture("pypi", "six.json"))
        .Json("/simple/requests/", Fixture("pypi", "requests.json"))
        .Bytes(Six1170WheelPath, File.ReadAllBytes(Fixture("pypi", "six-1.17.0-py2.py3-none-any.whl")));

    /// <summary>
    /// The recorded nuget.org v3 API: flat container version lists, registrations and catalog leaves
    /// for Microsoft.Bcl.HashCode (1.1.0, 1.1.1, 6.0.0), Newtonsoft.Json (10.0.3, 13.0.3, 13.0.4; its
    /// registration page isn't inlined) and Microsoft.SourceLink.GitHub (11.0.100), and HashCode 6.0.0's package.
    /// </summary>
    public static RecordedUpstream NuGet()
    {
        var upstream = new RecordedUpstream()
            .Bytes("/v3-flatcontainer/microsoft.bcl.hashcode/6.0.0/microsoft.bcl.hashcode.6.0.0.nupkg", File.ReadAllBytes(Fixture("nuget", "microsoft.bcl.hashcode.6.0.0.nupkg")))
            .Json("/v3/registration5-gz-semver2/newtonsoft.json/page/10.0.3/13.0.4.json", Fixture("nuget", "newtonsoft.json.registration-page.json"));
        foreach (var id in new[] { "microsoft.bcl.hashcode", "newtonsoft.json", "microsoft.sourcelink.github" })
        {
            upstream
                .Json($"/v3-flatcontainer/{id}/index.json", Fixture("nuget", $"{id}.versions.json"))
                .Json($"/v3/registration5-gz-semver2/{id}/index.json", Fixture("nuget", $"{id}.registration.json"));
        }

        foreach (var leaf in Directory.GetFiles(Fixture("nuget"), "catalog.*.json"))
        {
            var id = JsonNode.Parse(File.ReadAllText(leaf))!["@id"]!.GetValue<string>();
            upstream.Json(new Uri(id).AbsolutePath, leaf);
        }

        return upstream;
    }

    /// <summary>The sha512 of Microsoft.Bcl.HashCode 6.0.0's package, as nuget.org's catalog records it.</summary>
    public const string HashCode600Integrity = "sha512-k0mXL9QMC7IN4nRuAHuLWykH8H/ng04IWmGSj72aqlaHztvyA6NNc90Nipuavy1iqByVwiJVoIDkNH/IlcnfLQ==";

    /// <summary>Where files.pythonhosted.org serves six 1.17.0's wheel.</summary>
    public const string Six1170WheelPath = "/packages/b7/ce/149a00dd41f10bc29e5921b496af8b574d8413afcd5e30dfa0ed46c2cc5e/six-1.17.0-py2.py3-none-any.whl";

    /// <summary>The sha256 of six 1.17.0's wheel, as PyPI lists it.</summary>
    public const string Six1170WheelSha256 = "4721f391ed90541fddacab5acf947aa0d3dc7d27b2e1e8eda2be8970586c3274";

    /// <summary>The sha256 of six 1.17.0's sdist, as PyPI lists it.</summary>
    public const string Six1170SdistSha256 = "ff70335d468e7eb6ec65b95b99d3a2836546063f63acc5171de367e834932a81";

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
