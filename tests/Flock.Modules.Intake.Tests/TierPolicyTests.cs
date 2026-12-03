using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Intake.Services;

namespace Flock.Modules.Intake.Tests;

/// <summary>The vet check's rules, one at a time: green joins on its own, amber needs a team lead, red a cyber lead.</summary>
public sealed class TierPolicyTests
{
    private static readonly UpstreamVersion Plain = new("sha512-x", "stevemao", "1.2.0", "stevemao", false, null, [], false, null);
    private static readonly Advisory Kev = new("GHSA-1", ["CVE-2099-1"], "Bad", AdvisorySeverity.High, false, true, 0.9, ["2.0.0"], "https://osv.dev/vulnerability/GHSA-1");
    private static readonly Advisory Mild = new("GHSA-2", [], "Meh", AdvisorySeverity.Low, false, false, 0.001, [], "https://osv.dev/vulnerability/GHSA-2");

    private static ItemEvidence Evaluate(UpstreamVersion? facts = null, string name = "left-pad", string version = "1.3.0", string[]? approved = null, Advisory[]? advisories = null, string[]? scopes = null) =>
        TierPolicy.Evaluate(name, version, facts ?? Plain, advisories ?? [], approved ?? ["1.2.0"], scopes ?? []);

    private static string[] Codes(ItemEvidence e) => [.. e.Signals.Select(s => s.Code)];

    [Fact]
    public void A_clean_version_in_the_same_lineage_is_green()
    {
        var evidence = Evaluate();

        Assert.Equal((Tier.Green, Lane.SameLineage), (evidence.Tier, evidence.Lane));
        Assert.Equal(["same-lineage"], Codes(evidence));
    }

    [Fact]
    public void A_new_package_needs_a_team_lead_once()
    {
        var evidence = Evaluate(approved: []);

        Assert.Equal((Tier.Amber, Lane.NewPackage), (evidence.Tier, evidence.Lane));
    }

    [Fact]
    public void A_new_major_version_is_amber()
    {
        var evidence = Evaluate(version: "2.0.0");

        Assert.Equal((Tier.Amber, Lane.MajorOrPublisherChange), (evidence.Tier, evidence.Lane));
        Assert.Contains("major-version", Codes(evidence));
    }

    [Fact]
    public void A_new_publisher_is_amber_even_in_a_trusted_scope()
    {
        var evidence = Evaluate(Plain with { Publisher = "mallory", PublisherChanged = true }, name: "@acme/ui", scopes: ["@acme"]);

        Assert.Equal((Tier.Amber, Lane.TrustedScope), (evidence.Tier, evidence.Lane));
        Assert.Contains("mallory", evidence.Signals.Single(s => s.Code == "publisher-changed").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_trusted_scope_is_green_without_lineage() =>
        Assert.Equal(Tier.Green, Evaluate(name: "@acme/ui", approved: [], scopes: ["@acme/"]).Tier);

    [Theory]
    [InlineData("install-scripts")]
    [InlineData("typosquat")]
    public void Install_scripts_and_look_alike_names_are_amber(string code)
    {
        var facts = code == "install-scripts" ? Plain with { InstallScripts = ["postinstall: node install.js"] } : Plain with { ResemblesPopular = "lodash" };

        var evidence = Evaluate(facts);

        Assert.Equal(Tier.Amber, evidence.Tier);
        Assert.Contains(code, Codes(evidence));
    }

    [Fact]
    public void Provenance_is_noted_but_never_lowers_a_tier()
    {
        var evidence = Evaluate(Plain with { HasProvenance = true }, approved: []);

        Assert.Equal(Tier.Amber, evidence.Tier);
        Assert.Contains("provenance", Codes(evidence));
    }

    [Fact]
    public void A_severe_advisory_is_red_and_says_why()
    {
        var evidence = Evaluate(advisories: [Kev, Mild]);

        Assert.Equal(Tier.Red, evidence.Tier);
        Assert.Equal("advisory.severe", evidence.Signals[0].Code);
        Assert.Equal("GHSA-1 (known exploited, high, EPSS 90%): Bad", evidence.Signals[0].Message);
        Assert.Equal(2, evidence.Advisories.Count);
    }

    [Fact]
    public void An_accepted_advisory_no_longer_holds_the_version_back()
    {
        var until = new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);
        var red = Evaluate(advisories: [Kev]);

        var cleared = TierPolicy.WithAdvisories(red, [Kev with { Accepted = new RiskAcceptance(Guid.NewGuid(), "Cy", until) }]);

        Assert.Equal(Tier.Green, cleared.Tier);
        Assert.Equal("GHSA-1: risk accepted by Cy until 2027-01-02.", cleared.Signals.Single(s => s.Code == "advisory.accepted").Message);
        Assert.Equal(until, TierPolicy.RiskAcceptedUntil(cleared));
        Assert.Null(TierPolicy.RiskAcceptedUntil(red));
    }

    [Fact]
    public void A_mild_advisory_is_amber() =>
        Assert.Equal(Tier.Amber, Evaluate(advisories: [Mild]).Tier);
}
