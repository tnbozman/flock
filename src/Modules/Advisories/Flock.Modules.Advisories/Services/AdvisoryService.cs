using System.Globalization;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Data;
using Flock.Modules.Advisories.Integration;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Identity.Contracts;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Advisories.Services;

/// <summary>What a scan of the flock found: versions with advisories, and how many were quarantined.</summary>
public sealed record ScanResult(int Checked, IReadOnlyList<ScanFinding> Affected, int Quarantined);

/// <summary>One version a scan found advisories on.</summary>
public sealed record ScanFinding(string Purl, IReadOnlyList<string> AdvisoryIds, bool Severe, bool Quarantined);

/// <summary>Which advisories affect package versions, and scanning the whole flock for them.</summary>
public interface IAdvisoryService
{
    Task<Result<IReadOnlyList<VersionAdvisories>>> FindAsync(string ecosystem, IReadOnlyList<AdvisoryQuery> versions, CancellationToken cancellationToken);

    Task<Result<VersionAdvisories>> ForPurlAsync(string purl, CancellationToken cancellationToken);

    /// <summary>Checks every version in the flock and quarantines, at once, those with a severe advisory nobody has accepted.</summary>
    Task<Result<ScanResult>> ScanAsync(PersonRef by, CancellationToken cancellationToken);
}

internal sealed partial class AdvisoryService(
    IVulnerabilityDatabase database,
    IKnownExploitedCatalog knownExploited,
    IExploitPrediction prediction,
    IAssessmentRepository assessments,
    INoticeRepository notices,
    ISender sender,
    IEventPublisher events,
    TimeProvider clock,
    ILogger<AdvisoryService> logger) : IAdvisoryService
{
    public const string EventSource = "/flock/advisories";
    public const string ScannerId = "flock:advisories";

    public async Task<Result<IReadOnlyList<VersionAdvisories>>> FindAsync(string ecosystem, IReadOnlyList<AdvisoryQuery> versions, CancellationToken cancellationToken)
    {
        ecosystem = ecosystem.ToLowerInvariant();
        if (versions.Count == 0)
        {
            return Result<IReadOnlyList<VersionAdvisories>>.Success([]);
        }

        IReadOnlyDictionary<AdvisoryQuery, IReadOnlyList<Vulnerability>> found;
        IReadOnlySet<string> exploited;
        IReadOnlyDictionary<string, double> scores;
        try
        {
            found = await database.QueryAsync(ecosystem, versions, cancellationToken);
            var cves = found.Values.SelectMany(v => v).SelectMany(v => v.Cves).Distinct(StringComparer.Ordinal).ToList();
            exploited = cves.Count == 0 ? new HashSet<string>() : await knownExploited.ListedAsync(cves, cancellationToken);
            scores = cves.Count == 0 ? new Dictionary<string, double>() : await prediction.ScoreAsync(cves, cancellationToken);
        }
        catch (AdvisorySourceException ex)
        {
            LogUnavailable(logger, ecosystem, ex.Message);
            return new Error(AdvisoryErrors.Unavailable, $"flock couldn't check advisories, so it can't say these versions are safe: {ex.Message}");
        }

        var now = clock.GetUtcNow();
        var live = (await assessments.ListForAsync(ecosystem, [.. versions.Select(v => v.Name)], cancellationToken))
            .Where(a => a.ExpiresAt > now)
            .ToList();

        return versions.Distinct().Select(v => new VersionAdvisories(v.Name, v.Version, [.. found.GetValueOrDefault(v, []).Select(vuln =>
        {
            var cves = vuln.Cves.ToList();
            var advisory = new Advisory(
                vuln.Id,
                vuln.Aliases,
                vuln.Summary,
                vuln.Severity,
                vuln.Malicious,
                cves.Any(exploited.Contains),
                cves.Select(c => scores.TryGetValue(c, out var s) ? s : (double?)null).Max(),
                vuln.FixedIn,
                vuln.Url ?? $"https://osv.dev/vulnerability/{Uri.EscapeDataString(vuln.Id)}")
            {
                Components = vuln.Components,
            };
            var acceptance = live
                .Where(a => a.Name == v.Name && a.Version == v.Version && a.Advisories.Contains(vuln.Id, StringComparer.Ordinal))
                .MaxBy(a => a.ExpiresAt);

            // Malware is never accepted, whatever an assessment says.
            return acceptance is null || vuln.Malicious
                ? advisory
                : advisory with { Accepted = new RiskAcceptance(acceptance.Id, acceptance.AssessorName, acceptance.ExpiresAt) };
        })])).ToList();
    }

    public async Task<Result<VersionAdvisories>> ForPurlAsync(string purl, CancellationToken cancellationToken)
    {
        if (!PackageUrl.TryParse(purl, out var parsed) || parsed.Version is null)
        {
            return new Error(AdvisoryErrors.InvalidPurl, "The purl must look like pkg:<type>/<name>@<version>.");
        }

        var found = await FindAsync(parsed.Type, [new AdvisoryQuery(parsed.FullName, parsed.Version)], cancellationToken);
        return found.IsSuccess ? found.Value!.Single() : found.Error!;
    }

    public async Task<Result<ScanResult>> ScanAsync(PersonRef by, CancellationToken cancellationToken)
    {
        var flock = await sender.SendAsync(new ListApprovedPackages(null), cancellationToken);
        var affected = new List<ScanFinding>();
        var quarantined = 0;
        var severeFound = 0;
        foreach (var ecosystem in flock.GroupBy(p => p.Ecosystem))
        {
            var found = await FindAsync(ecosystem.Key, [.. ecosystem.Select(p => new AdvisoryQuery(p.Name, p.Version))], cancellationToken);
            if (!found.IsSuccess)
            {
                return found.Error!;
            }

            var toQuarantine = new List<VersionToQuarantine>();
            foreach (var version in found.Value!.Where(v => v.Advisories.Count > 0))
            {
                var severe = version.Advisories.Where(a => a.Severe && a.Accepted is null).ToList();
                if (severe.Count > 0)
                {
                    toQuarantine.Add(new VersionToQuarantine(version.Name, version.Version, Reason(severe)));
                }

                var purl = PackageUrl.Create(ecosystem.Key, version.Name, version.Version).ToString();
                if (severe.Count == 0)
                {
                    await RaiseFoundAsync(purl, version.Advisories.Where(a => a.Accepted is null), cancellationToken);
                }

                affected.Add(new ScanFinding(
                    purl,
                    [.. version.Advisories.Select(a => a.Id)],
                    severe.Count > 0,
                    severe.Count > 0));
            }

            severeFound += toQuarantine.Count;
            if (toQuarantine.Count > 0)
            {
                quarantined += await sender.SendAsync(
                    new QuarantineVersions(ecosystem.Key, toQuarantine, ScannerId, $"flock advisories (scan by {by.Name})"), cancellationToken);
            }
        }

        LogScanned(logger, flock.Count, affected.Count, quarantined, by.Id);
        await events.PublishAsync(EventSource, new FlockScanned(flock.Count, affected.Count, quarantined, by.Name) { SevereFound = severeFound }, cancellationToken);
        return new ScanResult(flock.Count, affected, quarantined);
    }

    /// <summary>
    /// Tells an approved version's teams about advisories below severe, once each: not enough to quarantine, but worth
    /// knowing. (A severe one quarantines the version, which tells them already.)
    /// </summary>
    private async Task RaiseFoundAsync(string purl, IEnumerable<Advisory> advisories, CancellationToken cancellationToken)
    {
        foreach (var advisory in advisories)
        {
            if (await notices.TryRecordAsync(NoticeKinds.AdvisoryFound, $"{purl} {advisory.Id}", clock.GetUtcNow(), cancellationToken))
            {
                await events.PublishAsync(EventSource, new AdvisoryFound(purl, advisory.Id, advisory.Severity, advisory.Summary, advisory.FixedIn.Count > 0 ? advisory.FixedIn[0] : null, advisory.Url), cancellationToken);
            }
        }
    }

    /// <summary>The quarantine reason a developer sees at the gate: what, how bad, and the next step.</summary>
    internal static string Reason(IReadOnlyList<Advisory> severe)
    {
        var first = severe[0];
        var why = new List<string>();
        if (first.Malicious)
        {
            why.Add("malware");
        }

        if (first.KnownExploited)
        {
            why.Add("known exploited");
        }

        if (first.Severity >= AdvisorySeverity.High)
        {
            why.Add(first.Severity.ToString().ToLowerInvariant());
        }

        if (first.Epss >= Advisory.EpssThreshold)
        {
            why.Add(string.Create(CultureInfo.InvariantCulture, $"EPSS {Math.Round(first.Epss.Value * 100)}%"));
        }

        var more = severe.Count > 1 ? $" (and {severe.Count - 1} more)" : string.Empty;
        return $"{first.Id}{more}, {string.Join(", ", why)}: {first.Summary} A cyber lead can assess it in flock.";
    }

    [LoggerMessage(EventId = 7003, Level = LogLevel.Warning, Message = "Couldn't check {Ecosystem} advisories, failing closed: {Reason}")]
    private static partial void LogUnavailable(ILogger logger, string ecosystem, string reason);

    [LoggerMessage(EventId = 7004, Level = LogLevel.Information, Message = "Scanned {Checked} versions in the flock: {Affected} with advisories, {Quarantined} quarantined, by {By}")]
    private static partial void LogScanned(ILogger logger, int @checked, int affected, int quarantined, string by);
}
