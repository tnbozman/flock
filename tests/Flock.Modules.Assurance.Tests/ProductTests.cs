using System.Text.Json.Nodes;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Data;
using Flock.Modules.Assurance.Services;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Flock.Modules.Assurance.Tests;

/// <summary>
/// Sprint 13: products. CI records each release's SBOM against its application; flock works out, per application,
/// how long fixes have been available and not taken, against the risk profile's patch windows, and writes a VEX
/// per release. The sprint's demo: a fix out for 15 days on an internet-facing application is overdue, and the
/// finding closes when the next release takes it.
/// </summary>
public sealed class ProductTests : IAsyncLifetime
{
    private static readonly Guid PaymentsTeam = Guid.NewGuid();
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeEvents _events = new();
    private readonly FakeSender _sender = new();
    private readonly AssuranceOptions _options = new();
    private readonly Dictionary<string, PackageState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Advisory>> _advisories = new(StringComparer.Ordinal);
    private bool _feedsDown;
    private AssuranceDbContext _db = null!;

    private static readonly SbomSender PaymentsCi = new("github.com/acme/payments-api", "github.com/acme/payments-api", null, false, false);
    private static readonly SbomSender OtherCi = new("github.com/acme/cards", "github.com/acme/cards", null, false, false);
    private static readonly SbomSender PaymentsLead = new("Pat Lead", null, new PersonRef("keycloak:pat", "Pat Lead"), false, true);
    private static readonly SbomSender CardsLead = new("Cam Lead", null, new PersonRef("keycloak:cam", "Cam Lead"), false, true);
    private static readonly SbomSender Admin = new("Ada Admin", null, new PersonRef("keycloak:ada", "Ada Admin"), true, false);

    private static readonly Advisory TypesNode = new("GHSA-f1ck-mod0-0002", ["CVE-2099-0002"], "Type definitions for node misdescribe a deprecated API",
        AdvisorySeverity.Moderate, false, false, 0.01, ["22.2.0"], "https://osv.dev/vulnerability/GHSA-f1ck-mod0-0002");

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new AssuranceDbContext(new DbContextOptionsBuilder<AssuranceDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _sender.Answer<GetEcosystems, IReadOnlyList<string>>(_ => ["npm", "pypi", "nuget", "maven", "oci"]);
        _sender.Answer<GetVersionStates, IReadOnlyList<VersionState>>(q =>
            [.. q.Packages.Select(p => new VersionState(p, _states.GetValueOrDefault($"{p.Name}@{p.Version}", PackageState.Approved), null, null, null))]);
        _sender.Answer<FindAdvisories, Result<IReadOnlyList<VersionAdvisories>>>(q => _feedsDown
            ? new Error(AdvisoryErrors.Unavailable, "OSV didn't answer.")
            : Result<IReadOnlyList<VersionAdvisories>>.Success([.. q.Versions.Select(v => new VersionAdvisories(v.Name, v.Version, _advisories.GetValueOrDefault($"{v.Name}@{v.Version}") ?? []))]));
        _sender.Answer<GetTeamsOf, IReadOnlyList<TeamRef>>(q => q.PersonId == "keycloak:pat" ? [new(PaymentsTeam, "Payments")] : []);
        _sender.Answer<ListProjectPackages, IReadOnlyList<ProjectPackage>>(q =>
            q.Projects.Contains("payments-api") ? [new("payments-api", "npm", "@types/node", "22.1.0", true), new("payments-api", "npm", "express", "4.21.2", true)] : []);
        _advisories["@types/node@22.1.0"] = [TypesNode];

        await App("payments", internetFacing: true, environments: ["production", "staging"]);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private ProductService Products() => new(new GroupRepository(_db), new ProductRepository(_db), _sender, _events, Microsoft.Extensions.Options.Options.Create(_options), _clock, NullLogger<ProductService>.Instance);

    private async Task App(string key, bool internetFacing, string[] environments, string kind = "Application")
    {
        _db.Groups.Add(new GroupRecord
        {
            Key = key,
            Name = key == "payments" ? "Payments" : key,
            Kind = kind,
            OwnerTeamId = PaymentsTeam,
            OwnerTeamName = "Payments",
            Criticality = "high",
            InternetFacing = internetFacing,
            Environments = string.Join(' ', environments),
            UpdatedBy = "test",
            UpdatedAt = _clock.GetUtcNow(),
        });
        _db.Members.Add(new GroupMemberRecord { GroupKey = key, Kind = GroupMemberKinds.Project, Value = $"{key}-api" });
        _db.Members.Add(new GroupMemberRecord { GroupKey = key, Kind = GroupMemberKinds.Repository, Value = $"github.com/acme/{key}-api" });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private static string Sbom(string version, params string[] purls)
    {
        var components = new JsonArray([.. purls.Select(p => (JsonNode)new JsonObject { ["type"] = "library", ["name"] = p, ["purl"] = p })]);
        return new JsonObject
        {
            ["bomFormat"] = "CycloneDX",
            ["specVersion"] = "1.6",
            ["metadata"] = new JsonObject { ["component"] = new JsonObject { ["type"] = "application", ["name"] = "payments-api", ["version"] = version } },
            ["components"] = components,
        }.ToJsonString();
    }

    private async Task<ReleaseView> Record(string version, string environment, params string[] purls)
    {
        var result = await Products().RecordReleaseAsync(PaymentsCi, "payments", null, environment, Sbom(version, purls), default);
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value!;
    }

    private async Task<ApplicationStatus> Status(string key = "payments")
    {
        var result = await Products().StatusAsync(key, default);
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value!;
    }

    private static string Outcome(ApplicationStatus status, string id) => status.Checks.Single(c => c.Id == id).Outcome;

    private const string OldTypes = "pkg:npm/%40types/node@22.1.0";
    private const string FixedTypes = "pkg:npm/%40types/node@22.2.0";
    private const string Express = "pkg:npm/express@4.21.2";

    [Fact]
    public async Task A_fix_out_for_15_days_on_an_internet_facing_app_is_overdue_and_closes_when_the_next_release_takes_it()
    {
        // CI records 1.0.0 in production and staging: a fix for @types/node 22.1.0 is available.
        await Record("1.0.0", "production", OldTypes, Express);
        await Record("1.0.0", "staging", OldTypes, Express);
        var start = await Status();
        Assert.Equal("sbom", start.Source);
        var finding = Assert.Single(start.Findings);
        Assert.Equal(FindingStates.InWindow, finding.State);
        Assert.Equal("22.2.0", finding.FixedIn);
        Assert.Equal(14 * 24, finding.WindowHours);
        Assert.Equal(["production", "staging"], finding.Environments);
        Assert.Equal(Outcomes.Pass, Outcome(start, AppCheckIds.FixesInWindow));
        Assert.Equal(Outcomes.Pass, Outcome(start, AppCheckIds.SbomCurrent));
        Assert.Equal(Outcomes.Pass, Outcome(start, AppCheckIds.ComponentsApproved));

        // Fifteen days later nothing has shipped: two weeks is the window for an internet-facing application.
        _clock.Advance(TimeSpan.FromDays(15));
        Assert.Equal(1, await Products().EvaluateAllAsync(default));
        var late = await Status();
        Assert.Equal(FindingStates.Overdue, Assert.Single(late.Findings).State);
        Assert.Equal(Outcomes.Fail, Outcome(late, AppCheckIds.FixesInWindow));
        Assert.Equal(1, late.Summary.Overdue);
        var announced = _events.Published.OfType<ApplicationExposureChanged>().Last();
        Assert.Equal(1, announced.Overdue);
        Assert.Equal(PaymentsTeam, announced.OwnerTeamId);
        Assert.Equal([$"{OldTypes} GHSA-f1ck-mod0-0002 (fixed in 22.2.0)"], announced.NewlyOverdue);
        Assert.Contains(AppCheckIds.FixesInWindow, announced.FailedChecks);

        // Announced once, not every round.
        Assert.Equal(0, await Products().EvaluateAllAsync(default));

        // 1.1.0 takes the fix in production; staging still ships the old version, so it's still overdue there.
        await Record("1.1.0", "production", FixedTypes, Express);
        var partly = await Status();
        Assert.Equal(["staging"], Assert.Single(partly.Findings).Environments);

        await Record("1.1.0", "staging", FixedTypes, Express);
        var fixedNow = await Status();
        Assert.Empty(fixedNow.Findings);
        Assert.Equal(Outcomes.Pass, Outcome(fixedNow, AppCheckIds.FixesInWindow));
        var closed = _events.Published.OfType<ApplicationExposureChanged>().Last();
        Assert.Equal(0, closed.Overdue);
        Assert.Equal(1, closed.Closed);
        Assert.Equal(2, _events.Published.OfType<ReleaseRecorded>().Count(r => r.Version == "1.1.0"));

        // The release's VEX says the advisory was resolved since 1.0.0; 1.0.0's says it was exploitable and overdue.
        var vex = (await Products().VexAsync("payments", "1.1.0", "production", default)).Value!;
        Assert.Equal("CycloneDX", vex["bomFormat"]!.GetValue<string>());
        Assert.Equal("1.6", vex["specVersion"]!.GetValue<string>());
        var resolved = Assert.Single(vex["vulnerabilities"]!.AsArray())!;
        Assert.Equal("GHSA-f1ck-mod0-0002", resolved["id"]!.GetValue<string>());
        Assert.Equal("resolved", resolved["analysis"]!["state"]!.GetValue<string>());
        var old = (await Products().VexAsync("payments", "1.0.0", "production", default)).Value!;
        var open = Assert.Single(old["vulnerabilities"]!.AsArray())!;
        Assert.Equal("exploitable", open["analysis"]!["state"]!.GetValue<string>());
        Assert.Equal("update", open["analysis"]!["response"]![0]!.GetValue<string>());
        Assert.Equal(OldTypes, open["affects"]![0]!["ref"]!.GetValue<string>());
    }

    [Fact]
    public async Task Critical_or_exploited_fixes_get_48_hours_whatever_the_application()
    {
        _advisories["left-pad@1.1.3"] = [new("GHSA-f1ck-kev0-0001", ["CVE-2099-0001"], "Exploited", AdvisorySeverity.High, false, true, 0.9, ["1.3.0"], "https://osv.dev/x")];
        await App("ledger", internetFacing: false, environments: ["production"]);
        var ci = new SbomSender("github.com/acme/ledger-api", "github.com/acme/ledger-api", null, false, false);
        Assert.True((await Products().RecordReleaseAsync(ci, "ledger", "2.0.0", null, Sbom("2.0.0", "pkg:npm/left-pad@1.1.3", OldTypes), default)).IsSuccess);

        _clock.Advance(TimeSpan.FromHours(49));
        var status = await Status("ledger");
        Assert.Equal(FindingStates.Overdue, status.Findings.Single(f => f.Advisory == "GHSA-f1ck-kev0-0001").State);
        var slow = status.Findings.Single(f => f.Advisory == TypesNode.Id);
        Assert.Equal(FindingStates.InWindow, slow.State);
        Assert.Equal(30 * 24, slow.WindowHours);
    }

    [Fact]
    public async Task The_clock_starts_when_flock_first_saw_the_fix_so_a_later_release_of_the_same_package_inherits_it()
    {
        await Record("1.0.0", "production", OldTypes);
        _clock.Advance(TimeSpan.FromDays(10));
        _advisories["@types/node@22.1.1"] = [TypesNode];
        await Record("1.0.1", "production", "pkg:npm/%40types/node@22.1.1");

        var finding = Assert.Single((await Status()).Findings);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), finding.FixAvailableSince);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero), finding.Due);
    }

    [Fact]
    public async Task CI_records_only_for_applications_that_list_its_repository_and_leads_only_for_their_own_team()
    {
        var sbom = Sbom("1.0.0", Express);
        Assert.Equal(AssuranceErrors.SbomForbidden, (await Products().RecordReleaseAsync(OtherCi, "payments", null, "production", sbom, default)).Error!.Code);
        Assert.Equal(AssuranceErrors.SbomForbidden, (await Products().RecordReleaseAsync(CardsLead, "payments", null, "production", sbom, default)).Error!.Code);
        Assert.True((await Products().RecordReleaseAsync(PaymentsLead, "payments", null, "production", sbom, default)).IsSuccess);
        Assert.True((await Products().RecordReleaseAsync(Admin, "payments", null, "staging", sbom, default)).IsSuccess);
        Assert.Equal(AssuranceErrors.GroupNotFound, (await Products().RecordReleaseAsync(Admin, "nope", null, "production", sbom, default)).Error!.Code);

        await App("retail", internetFacing: false, environments: [], kind: "Portfolio");
        Assert.Equal(AssuranceErrors.NotAnApplication, (await Products().RecordReleaseAsync(Admin, "retail", null, null, sbom, default)).Error!.Code);
    }

    [Theory]
    [InlineData("""{"spdxVersion":"SPDX-2.3"}""", "CycloneDX")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.2","components":[]}""", "1.2")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6","components":[{"type":"library","name":"x"}]}""", "package URL")]
    [InlineData("not json", "isn't JSON")]
    public async Task An_SBOM_flock_cant_use_is_refused_with_a_reason(string sbom, string reason)
    {
        var result = await Products().RecordReleaseAsync(PaymentsCi, "payments", "1.0.0", "production", sbom, default);

        Assert.Equal(AssuranceErrors.SbomInvalid, result.Error!.Code);
        Assert.Contains(reason, result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_release_names_its_version_and_an_environment_the_application_deploys_to()
    {
        var noVersion = new JsonObject { ["bomFormat"] = "CycloneDX", ["specVersion"] = "1.5", ["components"] = new JsonArray(new JsonObject { ["purl"] = Express }) }.ToJsonString();
        Assert.Contains("version", (await Products().RecordReleaseAsync(PaymentsCi, "payments", null, "production", noVersion, default)).Error!.Message, StringComparison.Ordinal);
        Assert.Contains("production, staging", (await Products().RecordReleaseAsync(PaymentsCi, "payments", "1.0.0", null, noVersion, default)).Error!.Message, StringComparison.Ordinal);
        Assert.Contains("not qa", (await Products().RecordReleaseAsync(PaymentsCi, "payments", "1.0.0", "qa", noVersion, default)).Error!.Message, StringComparison.Ordinal);

        var recorded = await Products().RecordReleaseAsync(PaymentsCi, "payments", "1.0.0", "Production", noVersion, default);
        Assert.Equal("production", recorded.Value!.Environment);
        Assert.Equal("github.com/acme/payments-api", recorded.Value.RecordedBy);
    }

    [Fact]
    public async Task Only_the_current_and_previous_release_per_environment_are_kept_and_no_SBOM()
    {
        await Record("1.0.0", "production", Express);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await Record("1.1.0", "production", Express);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await Record("1.2.0", "production", Express, OldTypes);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await Record("1.2.0", "production", Express, OldTypes); // CI ran twice: replaced, not duplicated

        var releases = (await Status()).Releases;
        Assert.Equal(["1.2.0", "1.1.0"], releases.Select(r => r.Version));
        Assert.True(releases[0].Current);
        Assert.False(releases[1].Current);
        Assert.Equal(2, await _db.Releases.CountAsync());
        Assert.Equal(3, await _db.ReleaseComponents.CountAsync());
        Assert.Equal(AssuranceErrors.ReleaseNotFound, (await Products().VexAsync("payments", "1.0.0", null, default)).Error!.Code);
    }

    [Fact]
    public async Task Without_SBOMs_an_application_is_judged_from_its_lockfiles()
    {
        var status = await Status();

        Assert.Equal("lockfile", status.Source);
        Assert.Equal(Outcomes.Manual, Outcome(status, AppCheckIds.SbomCurrent));
        Assert.Equal(["lockfile"], Assert.Single(status.Findings).Environments);
    }

    [Fact]
    public async Task A_component_that_didnt_come_through_flock_fails_and_first_party_and_other_ecosystems_dont_count()
    {
        _options.Products.FirstParty.Add("pkg:npm/%40acme/");
        _states["sneaky@1.0.0"] = PackageState.Unknown;
        _states["gone@2.0.0"] = PackageState.MissingUpstream;
        await Record("1.0.0", "production", Express, "pkg:npm/sneaky@1.0.0", "pkg:npm/gone@2.0.0", "pkg:npm/%40acme/ui@3.0.0", "pkg:deb/debian/openssl@3.0.15?arch=amd64");

        var status = await Status();
        var approved = status.Checks.Single(c => c.Id == AppCheckIds.ComponentsApproved);
        Assert.Equal(Outcomes.Fail, approved.Outcome);
        Assert.Equal(2, approved.Counts["notApproved"]);
        Assert.Equal(1, approved.Counts["outside"]);
        Assert.Equal(1, approved.Counts["firstParty"]);
        Assert.Equal(Outcomes.Fail, Outcome(status, AppCheckIds.NoUnsupportedComponents));
        Assert.Equal(Outcomes.Fail, Outcome(status, AppCheckIds.SbomCurrent)); // staging has no SBOM yet
    }

    [Fact]
    public async Task A_vulnerability_with_no_fix_needs_an_in_date_risk_acceptance()
    {
        _advisories["is-even-shim@1.0.0"] = [new("GHSA-f1ck-nofx-0005", [], "No fix", AdvisorySeverity.High, false, false, null, [], "https://osv.dev/y")];
        await Record("1.0.0", "production", "pkg:npm/is-even-shim@1.0.0");
        Assert.Equal(Outcomes.Fail, Outcome(await Status(), AppCheckIds.ExceptionsCurrent));

        _advisories["is-even-shim@1.0.0"] = [_advisories["is-even-shim@1.0.0"][0] with { Accepted = new RiskAcceptance(Guid.NewGuid(), "Cy Lead", _clock.GetUtcNow().AddDays(90)) }];
        var accepted = await Status();
        Assert.Equal(Outcomes.Pass, Outcome(accepted, AppCheckIds.ExceptionsCurrent));
        Assert.Equal(FindingStates.Accepted, Assert.Single(accepted.Findings).State);

        var vex = (await Products().VexAsync("payments", "1.0.0", null, default)).Value!;
        Assert.Equal("will_not_fix", vex["vulnerabilities"]![0]!["analysis"]!["response"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task No_answer_from_the_advisory_feeds_is_never_no_exposure()
    {
        await Record("1.0.0", "production", OldTypes);
        _feedsDown = true;

        Assert.Equal(AssuranceErrors.AdvisoriesUnavailable, (await Products().StatusAsync("payments", default)).Error!.Code);
        Assert.Equal(0, await Products().EvaluateAllAsync(default));
    }
}
