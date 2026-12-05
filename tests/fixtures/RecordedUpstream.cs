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
    private Func<HttpRequestMessage, HttpResponseMessage>? _otherwise;

    public List<string> Requests { get; } = [];

    public static string Fixture(params string[] path) =>
        Path.Combine([AppContext.BaseDirectory, "fixtures", .. path]);

    /// <summary>The recorded npm registry: left-pad (15 versions, tarballs of 1.1.3, 1.2.0 and 1.3.0), @types/node (3 versions) and esbuild (3 versions).</summary>
    public static RecordedUpstream Npm() => new RecordedUpstream()
        .Json("/left-pad", Fixture("npm", "left-pad.json"))
        .Json("/@types%2fnode", Fixture("npm", "types-node.json"))
        .Json("/esbuild", Fixture("npm", "esbuild.json"))
        .Bytes("/left-pad/-/left-pad-1.3.0.tgz", File.ReadAllBytes(Fixture("npm", "left-pad-1.3.0.tgz")))
        .Bytes("/left-pad/-/left-pad-1.2.0.tgz", File.ReadAllBytes(Fixture("npm", "left-pad-1.2.0.tgz")))
        .Bytes("/left-pad/-/left-pad-1.1.3.tgz", File.ReadAllBytes(Fixture("npm", "left-pad-1.1.3.tgz")));

    /// <summary>The recorded Python Package Index: six (4 releases) and requests (3, one yanked), six 1.17.0's wheel, and the sdists of six 1.16.0 and 1.17.0.</summary>
    public static RecordedUpstream PyPI() => new RecordedUpstream()
        .Json("/simple/six/", Fixture("pypi", "six.json"))
        .Json("/simple/requests/", Fixture("pypi", "requests.json"))
        .Bytes(Six1170WheelPath, File.ReadAllBytes(Fixture("pypi", "six-1.17.0-py2.py3-none-any.whl")))
        .Bytes(Six1160SdistPath, File.ReadAllBytes(Fixture("pypi", "six-1.16.0.tar.gz")))
        .Bytes(Six1170SdistPath, File.ReadAllBytes(Fixture("pypi", "six-1.17.0.tar.gz")));

    /// <summary>
    /// The recorded nuget.org v3 API: flat container version lists, registrations and catalog leaves
    /// for Microsoft.Bcl.HashCode (1.1.0, 1.1.1, 6.0.0), Newtonsoft.Json (10.0.3, 13.0.3, 13.0.4; its
    /// registration page isn't inlined) and Microsoft.SourceLink.GitHub (11.0.100), and HashCode 1.1.1's and 6.0.0's packages.
    /// </summary>
    public static RecordedUpstream NuGet()
    {
        var upstream = new RecordedUpstream()
            .Bytes("/v3-flatcontainer/microsoft.bcl.hashcode/6.0.0/microsoft.bcl.hashcode.6.0.0.nupkg", File.ReadAllBytes(Fixture("nuget", "microsoft.bcl.hashcode.6.0.0.nupkg")))
            .Bytes("/v3-flatcontainer/microsoft.bcl.hashcode/1.1.1/microsoft.bcl.hashcode.1.1.1.nupkg", File.ReadAllBytes(Fixture("nuget", "microsoft.bcl.hashcode.1.1.1.nupkg")))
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

    /// <summary>
    /// Recorded Maven Central (<c>https://repo1.maven.org/maven2/</c>), played back from <c>fixtures/maven</c> in its
    /// own layout: org.slf4j:slf4j-api 2.0.9 (pom and jar), its parent org.slf4j:slf4j-parent 2.0.9 (pom only) and
    /// org.jspecify:jspecify 1.0.0 (pom, Gradle module, jar, sources and javadoc), each with its .sha1 file.
    /// </summary>
    public static RecordedUpstream Maven()
    {
        var upstream = new RecordedUpstream();
        var root = Fixture("maven");
        foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(f => Path.GetFileName(f) != "README.md"))
        {
            var bytes = File.ReadAllBytes(file);
            upstream.Route(MavenPath + Path.GetRelativePath(root, file).Replace('\\', '/'), () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes) { Headers = { LastModified = MavenPublished } },
            });
        }

        return upstream;
    }

    /// <summary>Where the recorded Maven repository lives on its host.</summary>
    public const string MavenPath = "/maven2/";

    /// <summary>When every recorded Maven file says it was last modified.</summary>
    public static readonly DateTimeOffset MavenPublished = new(2023, 8, 30, 9, 0, 0, TimeSpan.Zero);

    /// <summary>The sha256 of a recorded Maven file, lower-case hex, computed from the fixture.</summary>
    public static string MavenSha256(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Fixture(["maven", .. path.Split('/')]))));

    /// <summary>
    /// A recorded registry serving docker.io/library/hello-world: its multi-platform index, its linux/amd64
    /// manifest, and that manifest's config and layer, as the Distribution API serves them. Like Docker Hub,
    /// it answers 401 with a token challenge until asked with the token its token service hands out.
    /// </summary>
    public static RecordedUpstream Oci()
    {
        var upstream = new RecordedUpstream();
        var repository = "/v2/library/hello-world";
        bool Authorized(HttpRequestMessage r) => r.Headers.Authorization is { Scheme: "Bearer", Parameter: OciToken };
        HttpResponseMessage Challenge()
        {
            var response = new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{\"errors\":[{\"code\":\"UNAUTHORIZED\"}]}") };
            response.Headers.WwwAuthenticate.ParseAdd($"Bearer realm=\"https://auth.docker.io/token\",service=\"registry.docker.io\",scope=\"repository:library/hello-world:pull\"");
            return response;
        }

        void Serve(string path, byte[] content, string mediaType) =>
            upstream.Respond(path, r => Task.FromResult(Authorized(r)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType) } } }
                : Challenge()));

        Serve($"{repository}/manifests/{HelloWorldIndex}", File.ReadAllBytes(Fixture("oci", "hello-world.index.json")), "application/vnd.oci.image.index.v1+json");
        Serve($"{repository}/manifests/latest", File.ReadAllBytes(Fixture("oci", "hello-world.index.json")), "application/vnd.oci.image.index.v1+json");
        Serve($"{repository}/manifests/{HelloWorldAmd64}", File.ReadAllBytes(Fixture("oci", "hello-world.manifest-amd64.json")), "application/vnd.oci.image.manifest.v1+json");
        foreach (var blob in new[] { HelloWorldConfig, HelloWorldLayer })
        {
            Serve($"{repository}/blobs/{blob}", File.ReadAllBytes(Fixture("oci", "blob-" + blob["sha256:".Length..])), "application/octet-stream");
        }

        upstream.Respond("/token", r => Task.FromResult(r.RequestUri!.Query.Contains("scope=repository%3Alibrary%2Fhello-world%3Apull", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{{\"token\":\"{OciToken}\",\"expires_in\":300}}", System.Text.Encoding.UTF8, "application/json") }
            : new HttpResponseMessage(HttpStatusCode.Forbidden)));
        return upstream;
    }

    /// <summary>
    /// A Trivy report server (<c>Advisories:Trivy:ReportServer</c>) at <c>https://trivy.test/</c>: an empty
    /// report (nothing found) for any image, unless a test files one with <see cref="Report"/>.
    /// </summary>
    public static RecordedUpstream TrivyReports() =>
        new RecordedUpstream().Otherwise(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"SchemaVersion\":2,\"ArtifactType\":\"container_image\",\"Results\":[]}", System.Text.Encoding.UTF8, "application/json"),
        });

    /// <summary>Files a Trivy report for an image (<c>name@digest</c>).</summary>
    public RecordedUpstream Report(string image, string file) => Json("/" + image, file);

    /// <summary>Where the recorded Trivy report server lives.</summary>
    public const string TrivyServer = "https://trivy.test/";

    /// <summary>The pull token the recorded Docker Hub token service hands out.</summary>
    public const string OciToken = "recorded-pull-token";

    /// <summary>docker.io/library/hello-world's multi-platform image index (what <c>latest</c> pointed at when recorded).</summary>
    public const string HelloWorldIndex = "sha256:1e4c05b897a751332ce85c7e9449da2d93514ea2dea6dbb0e2753c9e949b2bfa";

    /// <summary>Its linux/amd64 image manifest, the first in the index.</summary>
    public const string HelloWorldAmd64 = "sha256:d1a8d0a4eeb63aff09f5f34d4d80505e0ba81905f36158cc3970d8e07179e59e";

    /// <summary>The linux/amd64 image's config blob.</summary>
    public const string HelloWorldConfig = "sha256:e2ac70e7319a02c5a477f5825259bd118b94e8b02c279c67afa63adab6d8685b";

    /// <summary>The linux/amd64 image's only layer.</summary>
    public const string HelloWorldLayer = "sha256:4f55086f7dd096d48b0e49be066971a8ed996521c2e190aa21b2435a847198b4";

    /// <summary>The sha512 of Microsoft.Bcl.HashCode 6.0.0's package, as nuget.org's catalog records it.</summary>
    public const string HashCode600Integrity = "sha512-k0mXL9QMC7IN4nRuAHuLWykH8H/ng04IWmGSj72aqlaHztvyA6NNc90Nipuavy1iqByVwiJVoIDkNH/IlcnfLQ==";

    /// <summary>Where files.pythonhosted.org serves six 1.17.0's wheel.</summary>
    public const string Six1160SdistPath = "/packages/71/39/171f1c67cd00715f190ba0b100d606d440a28c93c7714febeca8b79af85e/six-1.16.0.tar.gz";

    public const string Six1170SdistPath = "/packages/94/e7/b2c673351809dca68a0e064b6af791aa332cf192da575fd474ed7d6f16a2/six-1.17.0.tar.gz";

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

    /// <summary>Answers every path that has no route of its own, instead of 404.</summary>
    public RecordedUpstream Otherwise(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        _otherwise = respond;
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

        if (_routes.TryGetValue(path, out var respond))
        {
            return respond(request);
        }

        return Task.FromResult(_otherwise?.Invoke(request) ?? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":\"Not found\"}") });
    }
}
