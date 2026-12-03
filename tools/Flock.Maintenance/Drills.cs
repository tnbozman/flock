using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Flock.Maintenance;

/// <summary>
/// A simulated upstream change, applied to what a provider receives, to rehearse the nightly loop:
/// the check fails, an issue opens, and Claude is asked for a fix PR. Drills never touch flock's data.
/// </summary>
/// <param name="Name">How the nightly workflow and the tool name it.</param>
/// <param name="Ecosystem">The only provider it affects, or null for all of them.</param>
/// <param name="Description">What it simulates.</param>
/// <param name="Rewrite">Turns the upstream answer into the simulated one. It may call upstream or not.</param>
public sealed record Drill(string Name, string? Ecosystem, string Description, Func<HttpRequestMessage, Func<Task<HttpResponseMessage>>, Task<HttpResponseMessage>> Rewrite)
{
    public bool Applies(string ecosystem) => Ecosystem is null || string.Equals(Ecosystem, ecosystem, StringComparison.OrdinalIgnoreCase);

    public DelegatingHandler CreateHandler() => new Handler(this);

    private sealed class Handler(Drill drill) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            drill.Rewrite(request, () => base.SendAsync(request, cancellationToken));
    }
}

public static class Drills
{
    public static readonly IReadOnlyList<Drill> All =
    [
        new("pypi-simple-html-only", "pypi",
            "PyPI stops answering its JSON simple API (PEP 691) and serves only the HTML one (PEP 503), hashes in the link fragments.",
            async (request, upstream) =>
            {
                var response = await upstream();
                if (!request.RequestUri!.AbsolutePath.Contains("/simple/", StringComparison.Ordinal) || !response.IsSuccessStatusCode)
                {
                    return response;
                }

                using (response)
                {
                    var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
                    var html = new StringBuilder("<!DOCTYPE html>\n<html><body>\n");
                    foreach (var file in json["files"]?.AsArray() ?? [])
                    {
                        var url = WebUtility.HtmlEncode(file!["url"]!.GetValue<string>());
                        var sha256 = file["hashes"]?["sha256"]?.GetValue<string>();
                        var fragment = sha256 is null ? string.Empty : $"#sha256={sha256}";
                        html.Append(System.Globalization.CultureInfo.InvariantCulture, $"<a href=\"{url}{fragment}\">{WebUtility.HtmlEncode(file["filename"]!.GetValue<string>())}</a><br/>\n");
                    }

                    html.Append("</body></html>\n");
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html.ToString(), Encoding.UTF8, "text/html"), RequestMessage = request };
                }
            }),
        new("upstream-down", null,
            "Every registry answers 503 Service Unavailable.",
            (request, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("drill: upstream down"), RequestMessage = request })),
        new("npm-hash-swapped", "npm",
            "The npm registry publishes a different hash for every existing version: what a hijacked registry or account looks like.",
            async (request, upstream) =>
            {
                var response = await upstream();
                if (request.RequestUri!.AbsolutePath.Contains("/-/", StringComparison.Ordinal) || !response.IsSuccessStatusCode)
                {
                    return response;
                }

                using (response)
                {
                    var doc = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
                    var forged = Convert.ToBase64String(SHA512.HashData("flock drill"u8));
                    foreach (var (_, version) in doc["versions"]?.AsObject() ?? [])
                    {
                        if (version?["dist"] is JsonObject dist)
                        {
                            dist["integrity"] = "sha512-" + forged;
                            dist.Remove("shasum");
                        }
                    }

                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(doc.ToJsonString(), Encoding.UTF8, "application/json"), RequestMessage = request };
                }
            }),
    ];

    public static Drill Find(string name) =>
        All.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal))
        ?? throw new ArgumentException($"No drill '{name}'. Known: {string.Join(", ", All.Select(d => d.Name))}.", nameof(name));
}
