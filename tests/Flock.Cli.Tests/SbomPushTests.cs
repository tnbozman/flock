using System.Collections;
using System.Net;
using System.Text;

namespace Flock.Cli.Tests;

/// <summary>
/// Sprint 13: <c>flock sbom push</c> records a release's SBOM from CI, signed in with the job's own OIDC token, so no
/// secret is stored in the pipeline.
/// </summary>
public sealed class SbomPushTests : IDisposable
{
    private readonly string _bom = Path.GetTempFileName();
    private readonly Recorder _handler = new();
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();

    public SbomPushTests() => File.WriteAllText(_bom, """{"bomFormat":"CycloneDX","specVersion":"1.6","components":[]}""");

    public void Dispose()
    {
        File.Delete(_bom);
        _handler.Dispose();
        _out.Dispose();
        _err.Dispose();
    }

    private async Task<int> Run(Hashtable environment, params string[] args)
    {
        using var http = new HttpClient(_handler, disposeHandler: false);
        return await Cli.RunAsync(args, new DictionaryEnvironment(environment), http, _out, _err, default);
    }

    private static readonly Hashtable GitHubActions = new()
    {
        ["ACTIONS_ID_TOKEN_REQUEST_URL"] = "https://pipelines.actions.githubusercontent.com/token?api-version=2.0",
        ["ACTIONS_ID_TOKEN_REQUEST_TOKEN"] = "runtime-token",
        ["FLOCK_URL"] = "https://flock.example.com",
    };

    [Fact]
    public async Task In_GitHub_Actions_it_asks_for_an_OIDC_token_for_flock_and_records_the_release()
    {
        _handler.Answer("pipelines.actions.githubusercontent.com", HttpStatusCode.OK, """{"value":"gha-oidc-token"}""");
        _handler.Answer("flock.example.com", HttpStatusCode.Created, """{"environment":"production","version":"1.4.2","sha256":"abc","components":12}""");

        var code = await Run(GitHubActions, "sbom", "push", "--app", "APP-0042", "--file", _bom, "--version", "1.4.2", "--environment", "production");

        Assert.Equal(0, code);
        var tokenRequest = _handler.Requests[0];
        Assert.Equal("Bearer runtime-token", tokenRequest.Authorization);
        Assert.EndsWith("&audience=https%3A%2F%2Fflock.example.com", tokenRequest.Uri, StringComparison.Ordinal);
        var push = _handler.Requests[1];
        Assert.Equal("https://flock.example.com/api/v1/applications/APP-0042/sboms?version=1.4.2&environment=production", push.Uri);
        Assert.Equal("Bearer gha-oidc-token", push.Authorization);
        Assert.Contains("specVersion", push.Body, StringComparison.Ordinal);
        Assert.Contains("Recorded APP-0042 1.4.2 in production: 12 components", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refusal_is_explained_and_fails_the_step()
    {
        _handler.Answer("flock.example.com", HttpStatusCode.Forbidden, """{"title":"Application","detail":"Payments doesn't list the repository github.com/acme/cards."}""");

        var code = await Run(new Hashtable { ["FLOCK_ID_TOKEN"] = "gitlab-token", ["FLOCK_URL"] = "https://flock.example.com" }, "sbom", "push", "--app", "payments", "--file", _bom);

        Assert.Equal(1, code);
        Assert.Equal("Bearer gitlab-token", _handler.Requests.Single().Authorization);
        Assert.Contains("(403): Payments doesn't list the repository", _err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_credentials_nothing_is_sent()
    {
        var code = await Run(new Hashtable { ["FLOCK_URL"] = "https://flock.example.com" }, "sbom", "push", "--app", "payments", "--file", _bom);

        Assert.Equal(1, code);
        Assert.Empty(_handler.Requests);
        Assert.Contains("id-token: write", _err.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sbom")]
    [InlineData("sbom", "push", "--app", "payments")]
    [InlineData("sbom", "push", "--app", "payments", "--file", "x.json", "--url", "http://flock.example.com")]
    public async Task Wrong_use_shows_how_to_use_it(params string[] args)
    {
        Assert.Equal(2, await Run(new Hashtable { ["FLOCK_TOKEN"] = "t" }, args));
        Assert.Empty(_handler.Requests);
        Assert.Contains("Usage: flock sbom push", _err.ToString(), StringComparison.Ordinal);
    }

    private sealed record Sent(string Uri, string? Authorization, string Body);

    private sealed class Recorder : HttpMessageHandler
    {
        private readonly Dictionary<string, (HttpStatusCode Status, string Body)> _answers = new(StringComparer.Ordinal);

        public List<Sent> Requests { get; } = [];

        public void Answer(string host, HttpStatusCode status, string body) => _answers[host] = (status, body);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Sent(request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
            var (status, answer) = _answers[request.RequestUri.Host];
            return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }
}
