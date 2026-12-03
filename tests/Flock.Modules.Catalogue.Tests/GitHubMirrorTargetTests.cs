using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Flock.Modules.Catalogue.Integration;
using Flock.Modules.Catalogue.Services;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Catalogue.Tests;

/// <summary>Committing the mirror through GitHub's Git Data API, against a fake GitHub.</summary>
public sealed class GitHubMirrorTargetTests
{
    private static readonly MirrorFile LeftPad = new("npm/left-pad.yaml", "name: \"left-pad\"\n");

    private static GitHubMirrorTarget Target(FakeGitHub github) =>
        new(new HttpClient(github) { BaseAddress = new Uri("https://api.github.test/") },
            Options.Create(new MirrorOptions { Repository = "tnbozman/flock-allowlist", Branch = "main", Token = "t" }));

    [Fact]
    public async Task Files_are_committed_on_top_of_the_branch_as_a_fast_forward()
    {
        var github = new FakeGitHub();

        await Target(github).WriteAsync([LeftPad], "flock: update npm/left-pad.yaml", CancellationToken.None);

        Assert.Equal(
            ["GET git/ref/heads/main", "GET git/commits/head1", "POST git/trees", "POST git/commits", "PATCH git/refs/heads/main"],
            github.Calls);
        var tree = github.Bodies["POST git/trees"];
        Assert.Equal("tree1", tree["base_tree"]!.GetValue<string>());
        Assert.Equal("npm/left-pad.yaml", tree["tree"]![0]!["path"]!.GetValue<string>());
        Assert.Equal("100644", tree["tree"]![0]!["mode"]!.GetValue<string>());
        Assert.False(github.Bodies["PATCH git/refs/heads/main"]["force"]!.GetValue<bool>());
        Assert.Equal("head1", github.Bodies["POST git/commits"]["parents"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task Nothing_is_committed_when_nothing_changed()
    {
        var github = new FakeGitHub { NewTree = "tree1" };

        await Target(github).WriteAsync([LeftPad], "flock: update", CancellationToken.None);

        Assert.DoesNotContain("POST git/commits", github.Calls);
    }

    [Fact]
    public async Task When_the_branch_moved_the_commit_is_rebuilt_on_top()
    {
        var github = new FakeGitHub { RefusePatches = 1 };

        await Target(github).WriteAsync([LeftPad], "flock: update", CancellationToken.None);

        Assert.Equal(2, github.Calls.Count(c => c == "PATCH git/refs/heads/main"));
        Assert.Equal(2, github.Calls.Count(c => c == "GET git/ref/heads/main"));
    }

    [Fact]
    public async Task A_refusal_from_GitHub_is_an_error()
    {
        var github = new FakeGitHub { Status = HttpStatusCode.Forbidden };

        await Assert.ThrowsAsync<HttpRequestException>(() => Target(github).WriteAsync([LeftPad], "flock: update", CancellationToken.None));
    }

    private sealed class FakeGitHub : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];

        public Dictionary<string, JsonNode> Bodies { get; } = [];

        public string NewTree { get; init; } = "tree2";

        public int RefusePatches { get; set; }

        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath.Replace("/repos/tnbozman/flock-allowlist/", string.Empty, StringComparison.Ordinal);
            var call = $"{request.Method} {path}";
            Calls.Add(call);
            if (request.Content is not null)
            {
                Bodies[call] = JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken))!;
            }

            if (Status != HttpStatusCode.OK)
            {
                return new HttpResponseMessage(Status);
            }

            if (request.Method == HttpMethod.Patch && RefusePatches-- > 0)
            {
                return new HttpResponseMessage(HttpStatusCode.UnprocessableEntity);
            }

            var body = call switch
            {
                "GET git/ref/heads/main" => """{"object":{"sha":"head1"}}""",
                "GET git/commits/head1" => """{"tree":{"sha":"tree1"}}""",
                "POST git/trees" => $$"""{"sha":"{{NewTree}}"}""",
                "POST git/commits" => """{"sha":"commit2"}""",
                _ => "{}",
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
