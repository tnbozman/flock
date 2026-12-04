using System.Collections;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Flock.Cli;
using Flock.Modules.Assurance.Services;
using Flock.Tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 14's demo, kept as a regression test. flock seals 30 days. An auditor pulls them with the collector's
/// credentials, verifies all 30 offline against the published key, then deletes one: verifying again finds the
/// gap, and names the digest the next day expects there.
/// </summary>
public sealed class AuditorVerificationTests : IAsyncLifetime
{
    private readonly FlockHostFactory _host = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("flock-audit-").FullName;
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();

    public Task InitializeAsync()
    {
        _host.Settings["Assurance:Signing:Ephemeral"] = "true";
        _ = _host.Server;
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _host.Dispose();
        Directory.Delete(_dir, recursive: true);
        _out.Dispose();
        _err.Dispose();
        return Task.CompletedTask;
    }

    private async Task<int> Flock(params string[] args)
    {
        using var http = _host.CreateClient();
        var environment = new Hashtable
        {
            ["FLOCK_URL"] = "http://localhost/",
            ["FLOCK_TOKEN"] = TestTokens.Keycloak("service-account-evidence-hound", "flock.evidence-collector"),
        };
        return await Cli.Cli.RunAsync(args, new DictionaryEnvironment(environment), http, _out, _err, default);
    }

    private static string Text(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task An_auditor_verifies_30_sealed_days_offline_and_finds_the_gap_a_deleted_day_leaves()
    {
        // Something happens on the first day, so there is a day to start sealing from.
        using (var dev = _host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.developer")))
        {
            var lockfile = await File.ReadAllTextAsync(RecordedUpstream.Fixture("npm", "package-lock.json"));
            var submitted = await dev.PostAsJsonAsync(new Uri("/api/v1/requests", UriKind.Relative), new { ecosystem = "npm", project = "billing-web", justification = "Invoices", lockfile });
            Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
        }

        var first = Text(_host.Clock.GetUtcNow());
        _host.Clock.Offset = TimeSpan.FromDays(30);
        var last = Text(_host.Clock.GetUtcNow().AddDays(-1));
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            Assert.Equal(30, await scope.ServiceProvider.GetRequiredService<IEvidenceService>().SealDueAsync(default));
        }

        // The auditor saves the 30 days and the public key, and verifies them with nothing but the files.
        Assert.True(await Flock("evidence", "pull", "--out", _dir, "--from", first, "--to", last) == 0, _err.ToString());
        var key = Directory.GetFiles(_dir, "flock-evidence-*.pub").Single();
        Assert.True(await Flock("evidence", "verify", "--dir", _dir, "--key", key, "--from", first, "--to", last) == 0, _out.ToString() + _err);
        Assert.Contains($"30 days from {first} to {last} verified", _out.ToString(), StringComparison.Ordinal);

        // A day goes missing from what the auditor was given.
        var deleted = Text(_host.Clock.GetUtcNow().AddDays(-15));
        File.Delete(Path.Combine(_dir, $"{deleted}.dsse.json"));
        _out.GetStringBuilder().Clear();

        Assert.Equal(1, await Flock("evidence", "verify", "--dir", _dir, "--key", key, "--from", first, "--to", last));
        Assert.Contains($"MISSING {deleted}", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 day missing", _out.ToString(), StringComparison.Ordinal);
    }
}
