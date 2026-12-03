using System.Net;
using System.Security.Cryptography;

namespace Flock.Tests.Fixtures;

/// <summary>
/// Plays back recorded upstream registry answers. Unknown paths are 404, and any path can be
/// made to fail or to serve different bytes, to prove the gate never turns failure into an allow.
/// </summary>
public sealed class RecordedUpstream : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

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
        _routes[path] = respond;
        return this;
    }

    public static string Sha512(byte[] bytes) => "sha512-" + Convert.ToBase64String(SHA512.HashData(bytes));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        lock (Requests)
        {
            Requests.Add(path);
        }

        return Task.FromResult(_routes.TryGetValue(path, out var respond)
            ? respond()
            : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":\"Not found\"}") });
    }
}
