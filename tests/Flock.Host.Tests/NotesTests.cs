using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Flock.Host.Tests;

/// <summary>Sprint 15: notes on requests and versions over REST, for people and agents alike. A note never decides.</summary>
public sealed class NotesTests : IAsyncLifetime
{
    private readonly FlockHostFactory _host = new();

    public Task InitializeAsync()
    {
        _ = _host.Server;
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _host.Dispose();
        return Task.CompletedTask;
    }

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private HttpClient Person(string subject, params string[] roles) => _host.CreateClient(TestTokens.Keycloak(subject, roles));

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    [Fact]
    public async Task A_cyber_lead_notes_a_version_once_however_often_it_is_sent()
    {
        var cyber = Person("cyber", "flock.cyber-lead");
        var body = new { purl = "pkg:npm/left-pad@1.3.0", text = "Checked: no install scripts.", evidence = new[] { "install-scripts" } };

        var first = await cyber.SendAsync(new HttpRequestMessage(HttpMethod.Post, Path("/api/v1/notes")) { Content = JsonContent.Create(body), Headers = { { "Idempotency-Key", "k1" } } });
        var again = await cyber.SendAsync(new HttpRequestMessage(HttpMethod.Post, Path("/api/v1/notes")) { Content = JsonContent.Create(body), Headers = { { "Idempotency-Key", "k1" } } });

        var created = await Json(first, HttpStatusCode.Created);
        Assert.Equal(created.GetProperty("id").GetGuid(), (await Json(again, HttpStatusCode.OK)).GetProperty("id").GetGuid());
        var listed = await Json(await Person("reader", "flock.reader").GetAsync(Path("/api/v1/notes?purl=pkg:npm/left-pad@1.3.0")), HttpStatusCode.OK);
        var note = Assert.Single(listed.EnumerateArray());
        Assert.False(note.GetProperty("agent").GetBoolean());
        Assert.Equal("Keycloak cyber", note.GetProperty("authorName").GetString());
    }

    [Fact]
    public async Task Readers_and_admins_read_notes_but_dont_write_them()
    {
        var note = new { purl = "pkg:npm/left-pad@1.3.0", text = "hi" };

        Assert.Equal(HttpStatusCode.Forbidden, (await Person("reader", "flock.reader").PostAsJsonAsync(Path("/api/v1/notes"), note)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Person("keeper", "flock.admin").PostAsJsonAsync(Path("/api/v1/notes"), note)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _host.CreateClient().GetAsync(Path("/api/v1/notes?purl=pkg:npm/left-pad@1.3.0"))).StatusCode);
    }

    [Fact]
    public async Task A_note_on_a_request_flock_doesnt_have_is_not_found()
    {
        var response = await Person("dev", "flock.developer").PostAsJsonAsync(Path("/api/v1/notes"), new { requestId = Guid.NewGuid(), text = "hi" });

        Assert.EndsWith("#agents.unknown-request", (await Json(response, HttpStatusCode.NotFound)).GetProperty("type").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_note_about_nothing_is_explained()
    {
        var response = await Person("dev", "flock.developer").PostAsJsonAsync(Path("/api/v1/notes"), new { text = "hi" });

        Assert.EndsWith("#agents.invalid-note", (await Json(response, HttpStatusCode.BadRequest)).GetProperty("type").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await Person("dev", "flock.developer").GetAsync(Path("/api/v1/notes"))).StatusCode);
    }
}
