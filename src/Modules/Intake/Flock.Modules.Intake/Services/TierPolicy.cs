using System.Globalization;
using Flock.BuildingBlocks.Packages;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Intake.Contracts;

namespace Flock.Modules.Intake.Services;

/// <summary>Settings under <c>Intake</c>.</summary>
public sealed class IntakeOptions
{
    public const string Section = "Intake";

    /// <summary>
    /// Package scopes the organisation trusts, such as its own (<c>@acme/</c>). Versions in them take
    /// the trusted-scope lane: green unless the evidence says otherwise. Empty by default.
    /// </summary>
    public List<string> TrustedScopes { get; set; } = [];
}

/// <summary>
/// The vet check's rules: evidence in, a lane and a tier out. A version is green only when nothing
/// needs a person's eyes: same lineage or a trusted scope, no advisories it hasn't been cleared of,
/// no install scripts, no new publisher, no look-alike name. Pure: no I/O, so every rule is tested.
/// </summary>
public static class TierPolicy
{
    private const string AdvisoryPrefix = "advisory";

    /// <summary>
    /// Weighs everything flock knows about one version waiting for a decision. <paramref name="approved"/>
    /// lists the versions of the same package already in the flock.
    /// </summary>
    public static ItemEvidence Evaluate(
        string name,
        string version,
        UpstreamVersion facts,
        IReadOnlyList<Advisory> advisories,
        IReadOnlyCollection<string> approved,
        IReadOnlyCollection<string> trustedScopes)
    {
        var signals = new List<Signal>();
        var newestApproved = approved.Order(VersionOrder.Instance).LastOrDefault();
        var lane = Lane(name, version, facts, newestApproved, trustedScopes);
        switch (lane)
        {
            case Contracts.Lane.TrustedScope:
                signals.Add(new("trusted-scope", Tier.Green, "In a scope your organisation trusts."));
                break;
            case Contracts.Lane.SameLineage:
                signals.Add(new("same-lineage", Tier.Green, $"Another version of it is in the flock ({newestApproved})."));
                break;
            case Contracts.Lane.NewPackage:
                signals.Add(new("new-package", Tier.Amber, "New to the flock: no version of it is approved yet."));
                break;
            case Contracts.Lane.MajorOrPublisherChange when Major(version) != Major(newestApproved):
                signals.Add(new("major-version", Tier.Amber, $"A new major version: the flock has {newestApproved}."));
                break;
        }

        if (facts.PublisherChanged)
        {
            signals.Add(new("publisher-changed", Tier.Amber,
                $"Published by {facts.Publisher}; the version before it ({facts.PreviousVersion}) was published by {facts.PreviousPublisher}."));
        }

        if (facts.InstallScripts.Count > 0)
        {
            signals.Add(new("install-scripts", Tier.Amber, $"Runs code when installed: {string.Join("; ", facts.InstallScripts)}."));
        }

        if (facts.ResemblesPopular is { } popular)
        {
            signals.Add(new("typosquat", Tier.Amber, $"Its name is a slip away from the popular package {popular}. Check it's the one you meant."));
        }

        if (facts.HasProvenance)
        {
            signals.Add(new("provenance", Tier.Green, "Built in CI with a signed provenance attestation."));
        }

        var evidence = new ItemEvidence(
            Tier.Green, lane, signals, [], facts.Publisher, facts.PreviousVersion, facts.PreviousPublisher,
            facts.PublishedAt, facts.HasProvenance, facts.InstallScripts, facts.ResemblesPopular);
        return WithAdvisories(evidence, advisories);
    }

    /// <summary>Replaces the advisories in existing evidence, after an assessment or a new scan, and re-tiers it.</summary>
    public static ItemEvidence WithAdvisories(ItemEvidence evidence, IReadOnlyList<Advisory> advisories)
    {
        var signals = evidence.Signals.Where(s => !s.Code.StartsWith(AdvisoryPrefix, StringComparison.Ordinal)).ToList();
        foreach (var advisory in advisories)
        {
            signals.Add(advisory switch
            {
                { Accepted: { } accepted } => new($"{AdvisoryPrefix}.accepted", Tier.Green,
                    $"{advisory.Id}: risk accepted by {accepted.By} until {accepted.Until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}."),
                { Severe: true } => new($"{AdvisoryPrefix}.severe", Tier.Red, $"{advisory.Id} ({Why(advisory)}): {advisory.Summary}"),
                _ => new(AdvisoryPrefix, Tier.Amber, $"{advisory.Id} ({advisory.Severity.ToString().ToLowerInvariant()}): {advisory.Summary}"),
            });
        }

        return evidence with
        {
            Tier = signals.Select(s => s.Level).DefaultIfEmpty(Tier.Green).Max(),
            Signals = [.. signals.OrderByDescending(s => s.Level)],
            Advisories = [.. advisories.Select(a => new ItemAdvisory(
                a.Id, a.Summary, a.Severity.ToString(), a.Malicious, a.KnownExploited, a.Epss, a.FixedIn, a.Url, a.Severe,
                a.Accepted?.By, a.Accepted?.Until) { In = [.. a.Components.Select(c => c.ToString())] })],
        };
    }

    /// <summary>When the risk accepted on this version's severe advisories runs out, if any were accepted.</summary>
    public static DateTimeOffset? RiskAcceptedUntil(ItemEvidence? evidence) =>
        evidence?.Advisories.Where(a => a.Severe && a.AcceptedUntil is not null).Select(a => a.AcceptedUntil).Min();

    private static Lane Lane(string name, string version, UpstreamVersion facts, string? newestApproved, IReadOnlyCollection<string> trustedScopes)
    {
        if (trustedScopes.Any(scope => name.StartsWith(scope.EndsWith('/') ? scope : scope + "/", StringComparison.Ordinal)))
        {
            return Contracts.Lane.TrustedScope;
        }

        if (newestApproved is null)
        {
            return Contracts.Lane.NewPackage;
        }

        return facts.PublisherChanged || Major(version) != Major(newestApproved)
            ? Contracts.Lane.MajorOrPublisherChange
            : Contracts.Lane.SameLineage;
    }

    // An image digest has no major version: every digest of an image is the same lineage.
    private static string? Major(string? version) => version is null || version.Contains(':', StringComparison.Ordinal) ? null : version.Split('.', 2)[0];

    private static string Why(Advisory advisory)
    {
        var why = new List<string>();
        if (advisory.Malicious)
        {
            why.Add("malware");
        }

        if (advisory.KnownExploited)
        {
            why.Add("known exploited");
        }

        if (advisory.Severity != AdvisorySeverity.Unknown)
        {
            why.Add(advisory.Severity.ToString().ToLowerInvariant());
        }

        if (advisory.Epss is { } epss)
        {
            why.Add(string.Create(CultureInfo.InvariantCulture, $"EPSS {Math.Round(epss * 100)}%"));
        }

        return string.Join(", ", why);
    }
}
