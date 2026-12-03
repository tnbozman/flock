using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>Decisions made in flock appear in the read-only allowlist mirror.</summary>
public sealed class AllowlistMirrorTests : IAsyncLifetime
{
    private readonly string _mirror = Path.Combine(Path.GetTempPath(), "flock-mirror-" + Guid.NewGuid().ToString("N"));
    private readonly FlockHostFactory _host = new();

    public Task InitializeAsync()
    {
        _host.Settings["Catalogue:Mirror:Kind"] = "directory";
        _host.Settings["Catalogue:Mirror:Path"] = _mirror;
        _host.Settings["Catalogue:Mirror:Delay"] = "00:00:00.050";
        _ = _host.Server;
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _host.Dispose();
        if (Directory.Exists(_mirror))
        {
            Directory.Delete(_mirror, recursive: true);
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task An_approval_is_written_to_the_mirror_with_who_decided_and_the_hash()
    {
        var dev = _host.CreateClient(TestTokens.Keycloak("dev", "flock.developer"));
        var shepherd = _host.CreateClient(TestTokens.Keycloak("shepherd", "flock.team-lead"));
        var lockfile = File.ReadAllText(RecordedUpstream.Fixture("npm", "package-lock.json"));
        var submitted = await dev.PostAsJsonAsync(new Uri("/api/v1/requests", UriKind.Relative), new { ecosystem = "npm", project = "billing-web", justification = "Padding", lockfile });
        var id = (await submitted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("summary").GetProperty("id").GetGuid();

        var approved = await shepherd.PostAsJsonAsync(new Uri($"/api/v1/review/{id}/approve", UriKind.Relative), new { });

        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var leftPad = await WaitForAsync(Path.Combine(_mirror, "npm", "left-pad.yaml"));
        Assert.Contains("state: approved", leftPad, StringComparison.Ordinal);
        Assert.Contains(RecordedUpstream.LeftPad130Integrity, leftPad, StringComparison.Ordinal);
        Assert.Contains("decided_by: \"Keycloak shepherd\"", leftPad, StringComparison.Ordinal);
        Assert.Contains(id.ToString(), leftPad, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_mirror, "npm", "@types", "node.yaml")));
    }

    private static async Task<string> WaitForAsync(string path)
    {
        for (var i = 0; i < 100 && !File.Exists(path); i++)
        {
            await Task.Delay(100);
        }

        return await File.ReadAllTextAsync(path);
    }
}
