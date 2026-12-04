using System.Collections;
using System.Net;
using System.Text;

namespace Flock.Cli.Tests;

/// <summary>
/// Sprint 14: <c>flock evidence pull</c> saves the sealed days of a period, exactly as flock serves them, and the
/// public key, so an auditor can keep them and verify them offline.
/// </summary>
public sealed class EvidencePullTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "flock-pull-" + Guid.NewGuid().ToString("N"));
    private readonly Paths _handler = new();
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        _handler.Dispose();
        _out.Dispose();
        _err.Dispose();
    }

    private async Task<int> Run(Hashtable environment, params string[] args)
    {
        using var http = new HttpClient(_handler, disposeHandler: false);
        return await Cli.RunAsync(args, new DictionaryEnvironment(environment), http, _out, _err, default);
    }

    [Fact]
    public async Task It_saves_each_sealed_day_as_served_and_the_public_key()
    {
        _handler.Answer("/api/v1/evidence/days?from=2026-11-01&to=2026-11-03", """[{"date":"2026-11-03","sha256":"c"},{"date":"2026-11-02","sha256":"b"},{"date":"2026-11-01","sha256":"a"}]""");
        foreach (var day in new[] { "2026-11-01", "2026-11-02", "2026-11-03" })
        {
            _handler.Answer($"/api/v1/evidence/days/{day}", $$"""{"payloadType":"application/vnd.in-toto+json","payload":"{{day}}" ,"signatures":[]}""");
        }

        _handler.Answer("/api/v1/evidence/keys", """[{"keyId":"0123456789abcdef","algorithm":"ecdsa-p256-sha256","publicKeyPem":"-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----\n","ephemeral":false}]""");

        var code = await Run(new Hashtable { ["FLOCK_TOKEN"] = "collector-token", ["FLOCK_URL"] = "https://flock.example.com" },
            "evidence", "pull", "--out", _dir, "--from", "2026-11-01", "--to", "2026-11-03");

        Assert.True(code == 0, _err.ToString());
        Assert.All(_handler.Requests.Where(r => !r.Uri.EndsWith("/keys", StringComparison.Ordinal)), r => Assert.Equal("Bearer collector-token", r.Authorization));
        Assert.Equal("""{"payloadType":"application/vnd.in-toto+json","payload":"2026-11-02" ,"signatures":[]}""", File.ReadAllText(Path.Combine(_dir, "2026-11-02.dsse.json")));
        Assert.Contains("-----BEGIN PUBLIC KEY-----", File.ReadAllText(Path.Combine(_dir, "flock-evidence-0123456789abcdef.pub")), StringComparison.Ordinal);
        Assert.Contains("Saved 3 sealed days (2026-11-01 to 2026-11-03)", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("key 0123456789abcdef", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Days_already_saved_are_not_fetched_again()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "2026-11-01.dsse.json"), "kept");
        _handler.Answer("/api/v1/evidence/days", """[{"date":"2026-11-02","sha256":"b"},{"date":"2026-11-01","sha256":"a"}]""");
        _handler.Answer("/api/v1/evidence/days/2026-11-02", "{}");
        _handler.Answer("/api/v1/evidence/keys", "[]");

        var code = await Run(new Hashtable { ["FLOCK_TOKEN"] = "t" }, "evidence", "pull", "--out", _dir, "--url", "https://flock.example.com");

        Assert.Equal(0, code);
        Assert.Equal("kept", File.ReadAllText(Path.Combine(_dir, "2026-11-01.dsse.json")));
        Assert.DoesNotContain(_handler.Requests, r => r.Uri.EndsWith("/2026-11-01", StringComparison.Ordinal));
        Assert.Contains("1 already saved", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refusal_fails_the_pull()
    {
        _handler.Answer("/api/v1/evidence/days", """{"detail":"No evidence role."}""", HttpStatusCode.Forbidden);

        var code = await Run(new Hashtable { ["FLOCK_TOKEN"] = "t", ["FLOCK_URL"] = "https://flock.example.com" }, "evidence", "pull", "--out", _dir);

        Assert.Equal(1, code);
        Assert.Contains("(403): No evidence role.", _err.ToString(), StringComparison.Ordinal);
    }

    private sealed record Sent(string Uri, string? Authorization);

    private sealed class Paths : HttpMessageHandler
    {
        private readonly Dictionary<string, (HttpStatusCode Status, string Body)> _answers = new(StringComparer.Ordinal);

        public List<Sent> Requests { get; } = [];

        public void Answer(string pathAndQuery, string body, HttpStatusCode status = HttpStatusCode.OK) => _answers[pathAndQuery] = (status, body);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new Sent(request.RequestUri!.ToString(), request.Headers.Authorization?.ToString()));
            var (status, answer) = _answers.TryGetValue(request.RequestUri.PathAndQuery, out var found) ? found : (HttpStatusCode.NotFound, "{}");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") });
        }
    }
}
