using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Flock.BuildingBlocks.Events;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Data;
using Flock.Modules.Assurance.Integration;
using Flock.Modules.Assurance.Services;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Review.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Flock.Modules.Assurance.Tests;

/// <summary>
/// Sprint 12: each UTC day flock seals what happened into twelve checks, signs it, and chains it to the day
/// before, so a GRC platform can show the supply chain was governed within an approved risk profile.
/// </summary>
public sealed class EvidenceTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero));
    private readonly FakeEvents _events = new();
    private readonly FakeSender _sender = new();
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly AssuranceOptions _options = new();
    private ReviewPolicyDocument _policy = new(AutoApproveGreen: true, AllowSelfApproval: false);
    private AssuranceDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new AssuranceDbContext(new DbContextOptionsBuilder<AssuranceDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _options.Signing.Key = _key.ExportPkcs8PrivateKeyPem();
        _sender.Answer<GetReviewPolicy, ReviewPolicyDocument>(_ => _policy);
        _sender.Answer<FindUsage, IReadOnlyList<PackageUsage>>(q => q.Name == "left-pad" ? [new("billing-web", null, true, false)] : []);
        _sender.Answer<GetVersionStates, IReadOnlyList<VersionState>>(q => [.. q.Packages.Select(p => new VersionState(p, PackageState.MissingUpstream, null, null, null))]);
        _sender.Answer<GetTeams, IReadOnlyList<TeamRef>>(_ => []);
    }

    public async Task DisposeAsync()
    {
        _key.Dispose();
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private IOptions<AssuranceOptions> Options => Microsoft.Extensions.Options.Options.Create(_options);

    private RiskProfileService Profiles() => new(new EvidenceRepository(_db), _sender, _events, Options, _clock, NullLogger<RiskProfileService>.Instance);

    private GroupService Groups() => new(new GroupRepository(_db), _sender, _events, _clock, NullLogger<GroupService>.Instance);

    private EvidenceService Evidence(IEvidenceSigner? signer = null) =>
        new(new EvidenceRepository(_db), Groups(), signer ?? new EvidenceSigner(Options, NullLogger<EvidenceSigner>.Instance), _sender, _events, Options, _clock, NullLogger<EvidenceService>.Instance);

    private EvidenceRecorder Recorder() => new(new EvidenceRepository(_db), Profiles(), _sender);

    private CloudEvent<T> Event<T>(T data)
        where T : IIntegrationEvent => CloudEvent<T>.Create("/flock/test", data, "corr", _clock);

    private static readonly PersonRef CyberLead = new("keycloak:cy", "Cy Lead");

    /// <summary>A quiet, well-run day: the policy noted, a profile approved, the flock scanned.</summary>
    private async Task QuietMorningAsync()
    {
        await Profiles().ObserveAsync(default);
        await Profiles().ApproveAsync(CyberLead, default);
        await Recorder().HandleAsync(Event(new FlockScanned(10, 0, 0, "the hourly watch") { SevereFound = 0 }), default);
    }

    private async Task<JsonObject> ChecksAsync(string date = "2026-12-02", string? group = null)
    {
        var result = await Evidence().ChecksAsync(date, group, null, default);
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value!;
    }

    private static string Outcome(JsonObject checks, string id) =>
        checks["checks"]!.AsArray().Single(c => c!["id"]!.GetValue<string>() == id)!["outcome"]!.GetValue<string>();

    private static long Count(JsonObject checks, string id, string count) =>
        checks["checks"]!.AsArray().Single(c => c!["id"]!.GetValue<string>() == id)!["counts"]![count]!.GetValue<long>();

    [Fact]
    public async Task A_day_with_an_integrity_mismatch_seals_as_a_failed_hash_check_signed_and_chained()
    {
        await QuietMorningAsync();
        _clock.Advance(TimeSpan.FromHours(2));
        await Recorder().HandleAsync(Event(new IntegrityMismatch("pkg:npm/left-pad@1.3.0", "sha512-abc", "download")), default);

        // Nothing is sealed while the day is going; the live checks already show it.
        Assert.Equal(0, await Evidence().SealDueAsync(default));
        var live = await ChecksAsync();
        Assert.False(live["sealed"]!.GetValue<bool>());
        Assert.False(live["final"]!.GetValue<bool>());
        Assert.Equal(Outcomes.Fail, Outcome(live, CheckIds.HashVerified));

        // After midnight UTC the day is sealed, once, however often the sealer runs.
        _clock.Advance(TimeSpan.FromHours(16));
        Assert.Equal(1, await Evidence().SealDueAsync(default));
        Assert.Equal(0, await Evidence().SealDueAsync(default));
        var sealedDay = await ChecksAsync();
        Assert.True(sealedDay["sealed"]!.GetValue<bool>());
        Assert.Equal("flock.evidence.checks/v1", sealedDay["schema"]!.GetValue<string>());
        Assert.Equal(Outcomes.Fail, Outcome(sealedDay, CheckIds.HashVerified));
        Assert.Equal(1, Count(sealedDay, CheckIds.HashVerified, "mismatches"));
        Assert.Equal(Outcomes.Pass, Outcome(sealedDay, CheckIds.PolicyMatchesProfile));
        Assert.Equal(Outcomes.Pass, Outcome(sealedDay, CheckIds.WatchCurrent));
        Assert.Equal(Outcomes.Manual, Outcome(sealedDay, CheckIds.BypassBlocked));
        Assert.Equal(12, sealedDay["checks"]!.AsArray().Count);

        var sealedEvent = _events.Published.OfType<DaySealed>().Single();
        Assert.Equal(("2026-12-02", 1, true), (sealedEvent.Date, sealedEvent.Failed, sealedEvent.Changed));
        Assert.Equal([CheckIds.HashVerified], sealedEvent.FailedChecks);

        // The envelope verifies with the public key, and its payload is the statement whose digest is published.
        var envelope = JsonNode.Parse((await Evidence().EnvelopeAsync("2026-12-02", default)).Value!)!;
        var payload = Convert.FromBase64String(envelope["payload"]!.GetValue<string>());
        var signature = Convert.FromBase64String(envelope["signatures"]![0]!["sig"]!.GetValue<string>());
        using var verifier = ECDsa.Create();
        verifier.ImportFromPem(new EvidenceSigner(Options, NullLogger<EvidenceSigner>.Instance).PublicKeyPem);
        Assert.True(verifier.VerifyData(EvidenceSigner.Pae("application/vnd.in-toto+json", payload), signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        Assert.Equal(sealedEvent.Sha256, Convert.ToHexStringLower(SHA256.HashData(payload)));
        var statement = JsonNode.Parse(payload)!;
        Assert.Equal("https://in-toto.io/Statement/v1", statement["_type"]!.GetValue<string>());
        Assert.Equal(EvidenceService.PredicateType, statement["predicateType"]!.GetValue<string>());
        Assert.DoesNotContain("Cy Lead", Encoding.UTF8.GetString(payload), StringComparison.Ordinal);

        // A quiet day after is sealed too, naming the day before, so a missing day would show.
        await Recorder().HandleAsync(Event(new FlockScanned(10, 0, 0, "the hourly watch") { SevereFound = 0 }), default);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(1, await Evidence().SealDueAsync(default));
        var next = await ChecksAsync("2026-12-03");
        Assert.Equal("2026-12-02", next["previous"]!["date"]!.GetValue<string>());
        Assert.Equal(sealedEvent.Sha256, next["previous"]!["sha256"]!.GetValue<string>());
        Assert.Equal(Outcomes.Pass, Outcome(next, CheckIds.HashVerified));
        Assert.True(_events.Published.OfType<DaySealed>().Last().Changed);
        var days = (await Evidence().DaysAsync(null, null, default)).Value!;
        Assert.Equal(["2026-12-03", "2026-12-02"], days.Select(d => d.Date));
    }

    [Fact]
    public async Task Without_a_signing_key_nothing_is_sealed()
    {
        _options.Signing.Key = null;
        await QuietMorningAsync();
        _clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(0, await Evidence().SealDueAsync(default));
        Assert.Equal(AssuranceErrors.DayNotSealed, (await Evidence().EnvelopeAsync("2026-12-02", default)).Error!.Code);
        Assert.False((await Evidence().StatusAsync(default)).SigningConfigured);
    }

    [Fact]
    public async Task A_policy_change_nobody_approves_becomes_drift_once_its_grace_runs_out()
    {
        await QuietMorningAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        _policy = _policy with { AutoApproveGreen = false };
        await Recorder().HandleAsync(Event(new ReviewPolicyChanged("auto-approve-green", "false", "Ada Admin")), default);

        // Still within its 24 hours: awaiting approval, not yet drift.
        var sameDay = await ChecksAsync();
        Assert.Equal(Outcomes.Pass, Outcome(sameDay, CheckIds.PolicyMatchesProfile));
        Assert.Equal(1, Count(sameDay, CheckIds.PolicyChangesApproved, "awaiting"));

        // Two days on, nobody approved it: the next day fails on drift and the change is unapproved.
        _clock.Advance(TimeSpan.FromDays(2));
        var dayAfter = await ChecksAsync("2026-12-03");
        Assert.Equal(Outcomes.Fail, Outcome(dayAfter, CheckIds.PolicyMatchesProfile));
        Assert.Equal(Outcomes.Fail, Outcome(await ChecksAsync(), CheckIds.PolicyChangesApproved));

        // Approving it now makes the policy match again, from now on; the days that drifted stay failed.
        Assert.True((await Profiles().ApproveAsync(CyberLead, default)).Matches);
        Assert.Equal(Outcomes.Fail, Outcome(await ChecksAsync("2026-12-03"), CheckIds.PolicyMatchesProfile));
    }

    [Fact]
    public async Task A_policy_change_another_person_approves_in_time_passes()
    {
        await QuietMorningAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        _policy = _policy with { AutoApproveGreen = false };
        await Recorder().HandleAsync(Event(new ReviewPolicyChanged("auto-approve-green", "false", "Ada Admin")), default);
        Assert.False((await Profiles().GetAsync(default)).Matches);
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.True((await Profiles().ApproveAsync(CyberLead, default)).Matches);

        _clock.Advance(TimeSpan.FromDays(1));
        var checks = await ChecksAsync();
        Assert.Equal(Outcomes.Pass, Outcome(checks, CheckIds.PolicyChangesApproved));
        Assert.Equal(Outcomes.Pass, Outcome(checks, CheckIds.PolicyMatchesProfile));
        Assert.Equal(120, Count(checks, CheckIds.PolicyMatchesProfile, "driftMinutes"));
    }

    [Fact]
    public async Task No_approved_risk_profile_fails_the_profile_check()
    {
        await Profiles().ObserveAsync(default);
        Assert.Equal(Outcomes.Fail, Outcome(await ChecksAsync(), CheckIds.PolicyMatchesProfile));
    }

    [Fact]
    public async Task Review_checks_catch_self_approval_slow_waits_long_acceptances_lost_sheep_and_leavers()
    {
        await QuietMorningAsync();
        var mine = Guid.NewGuid();
        var slow = Guid.NewGuid();
        await Recorder().HandleAsync(Event(new RequestSubmitted(mine, "npm", "billing-web", "Pat Lead", 1)), default);
        await Recorder().HandleAsync(Event(new RequestSubmitted(slow, "npm", "checkout", "Dev", 1)), default);
        _clock.Advance(TimeSpan.FromHours(1));
        await Recorder().HandleAsync(Event(new TreeApproved(mine, "npm", 1, "Pat Lead")), default);
        await Recorder().HandleAsync(Event(new PersonDeprovisioned("keycloak:sam", "Sam Gone", 1)), default);
        await Recorder().HandleAsync(Event(new RiskAccepted(Guid.NewGuid(), "npm", "left-pad", "1.3.0", ["GHSA-1"], _clock.GetUtcNow().AddDays(365), "Cy Lead")), default);
        await Recorder().HandleAsync(Event(new UpstreamMissing("pkg:npm/left-pad@1.3.0")), default);
        _clock.Advance(TimeSpan.FromHours(10));
        await Recorder().HandleAsync(Event(new TreeRejected(slow, "npm", "No.", null, "Sam Gone")), default);

        var checks = await ChecksAsync();
        Assert.Equal(Outcomes.Fail, Outcome(checks, CheckIds.SeparationOfDuties));
        Assert.Equal(Outcomes.Pass, Outcome(checks, CheckIds.WithinSla));
        Assert.Equal(2, Count(checks, CheckIds.WithinSla, "decisions"));
        Assert.Equal(Outcomes.Fail, Outcome(checks, CheckIds.AcceptancesCurrent));
        Assert.Equal(Outcomes.Pass, Outcome(checks, CheckIds.LostSheepRemoved));
        Assert.Equal(Outcomes.Fail, Outcome(checks, CheckIds.LeaversRemoved));

        // A slower risk profile would fail the same waits; a lost sheep still approved fails too.
        _options.ReviewSla.MedianHours = 0;
        _sender.Answer<GetVersionStates, IReadOnlyList<VersionState>>(q => [.. q.Packages.Select(p => new VersionState(p, PackageState.Approved, null, null, null))]);
        var stricter = await ChecksAsync();
        Assert.Equal(Outcomes.Fail, Outcome(stricter, CheckIds.WithinSla));
        Assert.Equal(Outcomes.Fail, Outcome(stricter, CheckIds.LostSheepRemoved));
    }

    [Fact]
    public async Task Evidence_scoped_to_a_group_counts_only_its_projects_and_flock_wide_facts()
    {
        await QuietMorningAsync();
        await Groups().CreateAsync(new GroupActor(new PersonRef("keycloak:admin", "Admin"), true, false),
            new GroupInput("billing", "Billing", "application", null, null, "high", true, [], ["billing-web"], []), default);
        await Recorder().HandleAsync(Event(new IntegrityMismatch("pkg:npm/left-pad@1.3.0", "sha512-abc", "download")), default);
        await Recorder().HandleAsync(Event(new IntegrityMismatch("pkg:npm/other@1.0.0", "sha512-abc", "download")), default);
        var request = Guid.NewGuid();
        await Recorder().HandleAsync(Event(new RequestSubmitted(request, "npm", "checkout", "Dev", 1)), default);

        var billing = await ChecksAsync(group: "billing");
        Assert.Equal("group", billing["scope"]!["kind"]!.GetValue<string>());
        Assert.Equal(1, Count(billing, CheckIds.HashVerified, "mismatches"));
        Assert.Equal(0, billing["counts"]!["requestsSubmitted"]!.GetValue<long>());
        Assert.Equal(Outcomes.Pass, Outcome(billing, CheckIds.WatchCurrent));

        var everything = await ChecksAsync();
        Assert.Equal(2, Count(everything, CheckIds.HashVerified, "mismatches"));
        Assert.Equal(1, everything["counts"]!["requestsSubmitted"]!.GetValue<long>());
        Assert.Equal(AssuranceErrors.GroupNotFound, (await Evidence().ChecksAsync("2026-12-02", "nope", null, default)).Error!.Code);
        Assert.Equal(AssuranceErrors.InvalidDate, (await Evidence().ChecksAsync("2026-12-09", null, null, default)).Error!.Code);
    }

    [Fact]
    public async Task An_event_delivered_twice_is_one_fact()
    {
        var envelope = Event(new IntegrityMismatch("pkg:npm/left-pad@1.3.0", "sha512-abc", "download"));
        await Recorder().HandleAsync(envelope, default);
        await Recorder().HandleAsync(envelope, default);
        Assert.Equal(1, await _db.Facts.CountAsync());
    }

    [Fact]
    public async Task Evidence_past_its_retention_is_removed_but_the_policy_history_stays()
    {
        _options.RetentionDays = 30;
        await QuietMorningAsync();
        _clock.Advance(TimeSpan.FromDays(2));
        await Evidence().SealDueAsync(default);
        _clock.Advance(TimeSpan.FromDays(40));
        Assert.True(await Evidence().PurgeAsync(default) > 0);
        Assert.Empty(await _db.Days.ToListAsync());
        Assert.Equal([FactKinds.PolicyObserved], await _db.Facts.Select(f => f.Kind).ToListAsync());
    }
}
