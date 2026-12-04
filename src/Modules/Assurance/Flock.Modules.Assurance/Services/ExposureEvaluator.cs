using System.Globalization;
using Flock.BuildingBlocks.Packages;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Catalogue.Contracts;

namespace Flock.Modules.Assurance.Services;

/// <summary>The five checks every application is held to, by id. Ids are stable; a new check gets a new id.</summary>
public static class AppCheckIds
{
    public const string SbomCurrent = "supplychain.app.sbom_current";
    public const string ComponentsApproved = "supplychain.app.components_approved";
    public const string FixesInWindow = "supplychain.app.fixes_in_window";
    public const string NoUnsupportedComponents = "supplychain.app.no_unsupported_components";
    public const string ExceptionsCurrent = "supplychain.app.exceptions_current";

    public static readonly IReadOnlyList<string> All = [SbomCurrent, ComponentsApproved, FixesInWindow, NoUnsupportedComponents, ExceptionsCurrent];
}

/// <summary>Where a finding stands. Stable strings: collectors map them.</summary>
public static class FindingStates
{
    /// <summary>A fix has been available longer than the patch window allows, and the release still ships the vulnerable version.</summary>
    public const string Overdue = "overdue";

    /// <summary>A fix is available and the window is still open.</summary>
    public const string InWindow = "in-window";

    /// <summary>Nothing fixes it yet, and no cyber lead has accepted the risk.</summary>
    public const string NoFix = "no-fix";

    /// <summary>A cyber lead accepted the risk, until a date.</summary>
    public const string Accepted = "accepted";
}

/// <summary>Whether flock governs a component.</summary>
public enum Governance
{
    /// <summary>An ecosystem flock is the gate for: it should be in the flock.</summary>
    Governed,

    /// <summary>An ecosystem flock doesn't gate, such as OS packages in an image or Go modules.</summary>
    Outside,

    /// <summary>One of your own packages (<c>Assurance:Products:FirstParty</c>).</summary>
    FirstParty,
}

/// <summary>What flock knows about one component of an application.</summary>
/// <param name="Purl">The component.</param>
/// <param name="Environments">Where it's deployed (or <c>lockfile</c> when no SBOM was recorded).</param>
/// <param name="Governance">Whether flock gates its ecosystem.</param>
/// <param name="State">Where it stands in the flock, for governed components.</param>
/// <param name="Advisories">The advisories affecting it.</param>
/// <param name="FixClocks">When flock first saw a fix (or malware report) listed, by advisory id, in Unix milliseconds.</param>
public sealed record ComponentFacts(
    PackageUrl Purl,
    IReadOnlyList<string> Environments,
    Governance Governance,
    PackageState? State,
    IReadOnlyList<Advisory> Advisories,
    IReadOnlyDictionary<string, long> FixClocks)
{
    /// <summary>What upstream says when its maintainers deprecated this version; null when they haven't.</summary>
    public string? Deprecated { get; init; }
}

/// <summary>Why a component counts as unsupported. Stable strings: collectors map them.</summary>
public static class UnsupportedReasons
{
    /// <summary>Deleted or yanked upstream: a lost sheep.</summary>
    public const string Lost = "lost";

    /// <summary>Its maintainers deprecated it (npm's deprecation, a PyPI project status).</summary>
    public const string Deprecated = "deprecated";
}

/// <summary>A component shipped that is no longer supported upstream, and why.</summary>
/// <param name="Purl">The component.</param>
/// <param name="Why">See <see cref="UnsupportedReasons"/>.</param>
/// <param name="Detail">What upstream said, for a deprecation.</param>
/// <param name="Environments">Where it's deployed.</param>
public sealed record UnsupportedComponent(string Purl, string Why, string? Detail, IReadOnlyList<string> Environments);

/// <summary>A release as the checks see it.</summary>
public sealed record ReleaseFacts(string Environment, string Version, long RecordedAtMs);

/// <summary>Everything one application evaluation needs.</summary>
/// <param name="InternetFacing">Shortens the patch window.</param>
/// <param name="Environments">The environments the application says it deploys to.</param>
/// <param name="FromLockfiles">True when no release SBOM was recorded and the components come from lockfile requests.</param>
/// <param name="Releases">The current release per environment.</param>
/// <param name="Components">Each component once, with the environments that ship it.</param>
/// <param name="NowMs">The time of the evaluation.</param>
public sealed record ExposureInput(
    bool InternetFacing,
    IReadOnlyList<string> Environments,
    bool FromLockfiles,
    IReadOnlyList<ReleaseFacts> Releases,
    IReadOnlyList<ComponentFacts> Components,
    long NowMs);

/// <summary>One known vulnerability in what an application ships, and where its patch window stands.</summary>
/// <param name="Purl">The component.</param>
/// <param name="Advisory">The advisory's id.</param>
/// <param name="Aliases">Its other ids, such as a CVE.</param>
/// <param name="Summary">One line on what it is.</param>
/// <param name="Severity"><c>unknown</c>, <c>low</c>, <c>moderate</c>, <c>high</c> or <c>critical</c>.</param>
/// <param name="KnownExploited">In CISA's Known Exploited Vulnerabilities catalog.</param>
/// <param name="Malicious">The package is malware: remove it, there's no fixed version.</param>
/// <param name="FixedIn">The lowest version that fixes it, if any.</param>
/// <param name="State">See <see cref="FindingStates"/>.</param>
/// <param name="FixAvailableSince">When flock first saw the fix listed: the start of the window.</param>
/// <param name="Due">When the window closes.</param>
/// <param name="WindowHours">The window that applies.</param>
/// <param name="AcceptedUntil">For an accepted risk, when the acceptance ends.</param>
/// <param name="Environments">Where the vulnerable version is deployed.</param>
/// <param name="Url">Where to read the advisory.</param>
public sealed record Finding(
    string Purl,
    string Advisory,
    IReadOnlyList<string> Aliases,
    string Summary,
    string Severity,
    bool KnownExploited,
    bool Malicious,
    string? FixedIn,
    string State,
    DateTimeOffset? FixAvailableSince,
    DateTimeOffset? Due,
    int? WindowHours,
    DateTimeOffset? AcceptedUntil,
    IReadOnlyList<string> Environments,
    string Url);

/// <summary>An application's checks and findings.</summary>
public sealed record ApplicationEvaluation(IReadOnlyList<CheckResult> Checks, IReadOnlyList<Finding> Findings)
{
    /// <summary>The components shipped that are lost upstream or deprecated.</summary>
    public IReadOnlyList<UnsupportedComponent> Unsupported { get; init; } = [];
}

/// <summary>
/// Works out an application's five checks from what it ships. Pure: the same input gives the same answer, so a
/// result can be re-derived and compared.
/// </summary>
public static class ExposureEvaluator
{
    private const long Hour = 3_600_000;

    /// <summary>The key a fix clock is kept under: the package, not the version, so every affected version shares it.</summary>
    public static string ClockKey(PackageUrl purl, string advisoryId) => $"{purl.Type}/{purl.FullName}#{advisoryId}";

    /// <summary>Whether an advisory starts a patch window: a fix is listed, or the package is malware (remove it).</summary>
    public static bool StartsClock(Advisory advisory) => advisory.Malicious || advisory.FixedIn.Count > 0;

    public static ApplicationEvaluation Evaluate(ExposureInput input, PatchWindowOptions windows)
    {
        var findings = new List<Finding>();
        foreach (var component in input.Components.Where(c => c.Governance != Governance.FirstParty))
        {
            foreach (var advisory in component.Advisories)
            {
                findings.Add(FindingFor(component, advisory, input, windows));
            }
        }

        findings = [.. findings.OrderBy(f => StateOrder(f.State)).ThenBy(f => f.Due ?? DateTimeOffset.MaxValue).ThenBy(f => f.Purl, StringComparer.Ordinal).ThenBy(f => f.Advisory, StringComparer.Ordinal)];
        var unsupported = Unsupported(input);
        return new ApplicationEvaluation(
            [SbomCurrent(input), ComponentsApproved(input), FixesInWindow(findings), NoUnsupported(unsupported), ExceptionsCurrent(findings)],
            findings)
        {
            Unsupported = unsupported,
        };
    }

    private static Finding FindingFor(ComponentFacts component, Advisory advisory, ExposureInput input, PatchWindowOptions windows)
    {
        var fixedIn = LowestFix(component.Purl.Version!, advisory.FixedIn);
        var severity = advisory.Severity.ToString().ToLowerInvariant();
        if (advisory.Accepted is { } accepted)
        {
            return New(FindingStates.Accepted, null, null, null, accepted.Until);
        }

        if (!StartsClock(advisory))
        {
            return New(FindingStates.NoFix, null, null, null, null);
        }

        var hours = advisory.Malicious || advisory.KnownExploited || advisory.Severity == AdvisorySeverity.Critical
            ? windows.CriticalHours
            : (input.InternetFacing ? windows.InternetFacingDays : windows.OtherDays) * 24;
        var since = component.FixClocks.TryGetValue(advisory.Id, out var ms) ? ms : input.NowMs;
        var due = since + (hours * Hour);
        return New(input.NowMs > due ? FindingStates.Overdue : FindingStates.InWindow, since, due, hours, null);

        Finding New(string state, long? since, long? due, int? hours, DateTimeOffset? until) => new(
            component.Purl.ToString(),
            advisory.Id,
            advisory.Aliases,
            advisory.Summary,
            severity,
            advisory.KnownExploited,
            advisory.Malicious,
            fixedIn,
            state,
            since is { } s ? DateTimeOffset.FromUnixTimeMilliseconds(s) : null,
            due is { } d ? DateTimeOffset.FromUnixTimeMilliseconds(d) : null,
            hours,
            until,
            component.Environments,
            advisory.Url);
    }

    private static CheckResult SbomCurrent(ExposureInput input)
    {
        if (input.FromLockfiles)
        {
            return new(AppCheckIds.SbomCurrent, Outcomes.Manual,
                "No release SBOM recorded: the application is judged from the lockfiles flock has seen. Record releases from CI to evidence what was deployed.",
                Counts(("environments", input.Environments.Count), ("withSbom", 0)));
        }

        var recorded = input.Releases.Select(r => r.Environment).ToHashSet(StringComparer.Ordinal);
        var missing = input.Environments.Where(e => !recorded.Contains(e)).ToList();
        return new(AppCheckIds.SbomCurrent, missing.Count == 0 ? Outcomes.Pass : Outcomes.Fail,
            missing.Count == 0
                ? $"Every environment ({string.Join(", ", recorded.Order(StringComparer.Ordinal))}) has its deployed release's SBOM."
                : $"No SBOM for what's deployed in {string.Join(", ", missing)}.",
            Counts(("environments", Math.Max(input.Environments.Count, recorded.Count)), ("withSbom", recorded.Count), ("missing", missing.Count)));
    }

    private static CheckResult ComponentsApproved(ExposureInput input)
    {
        var governed = input.Components.Where(c => c.Governance == Governance.Governed).ToList();
        var notApproved = governed.Count(c => c.State != PackageState.Approved);
        return new(AppCheckIds.ComponentsApproved, notApproved == 0 ? Outcomes.Pass : Outcomes.Fail,
            notApproved == 0
                ? $"All {governed.Count} components from ecosystems flock gates are in the flock."
                : $"{notApproved} of {governed.Count} components from ecosystems flock gates aren't in the flock: they came in another way, or have been quarantined, rejected or lost since.",
            Counts(
                ("components", input.Components.Count),
                ("governed", governed.Count),
                ("approved", governed.Count - notApproved),
                ("notApproved", notApproved),
                ("outside", input.Components.Count(c => c.Governance == Governance.Outside)),
                ("firstParty", input.Components.Count(c => c.Governance == Governance.FirstParty))));
    }

    private static CheckResult FixesInWindow(IReadOnlyList<Finding> findings)
    {
        var overdue = findings.Count(f => f.State == FindingStates.Overdue);
        var inWindow = findings.Count(f => f.State == FindingStates.InWindow);
        return new(AppCheckIds.FixesInWindow, overdue == 0 ? Outcomes.Pass : Outcomes.Fail,
            overdue == 0
                ? inWindow == 0 ? "No fix is waiting to be taken." : $"{inWindow} fixes are available and still within their window."
                : $"{overdue} fixes have been available longer than their window allows and aren't deployed.",
            Counts(("overdue", overdue), ("inWindow", inWindow), ("accepted", findings.Count(f => f.State == FindingStates.Accepted))));
    }

    private static List<UnsupportedComponent> Unsupported(ExposureInput input) =>
        [.. input.Components.Where(c => c.Governance != Governance.FirstParty)
            .Select(c => c.State == PackageState.MissingUpstream
                ? new UnsupportedComponent(c.Purl.ToString(), UnsupportedReasons.Lost, null, c.Environments)
                : c.Deprecated is { } message ? new UnsupportedComponent(c.Purl.ToString(), UnsupportedReasons.Deprecated, message, c.Environments) : null)
            .OfType<UnsupportedComponent>()
            .OrderBy(u => u.Purl, StringComparer.Ordinal)];

    private static CheckResult NoUnsupported(List<UnsupportedComponent> unsupported)
    {
        var lost = unsupported.Count(u => u.Why == UnsupportedReasons.Lost);
        var deprecated = unsupported.Count(u => u.Why == UnsupportedReasons.Deprecated);
        var parts = new List<string>();
        if (lost > 0)
        {
            parts.Add($"{lost} deleted or yanked upstream (lost sheep)");
        }

        if (deprecated > 0)
        {
            parts.Add($"{deprecated} deprecated by their maintainers");
        }

        return new(AppCheckIds.NoUnsupportedComponents, unsupported.Count == 0 ? Outcomes.Pass : Outcomes.Fail,
            unsupported.Count == 0
                ? "No component is missing upstream or deprecated by its maintainers."
                : $"Components still shipped that are unsupported: {string.Join(", and ", parts)}.",
            Counts(("lost", lost), ("deprecated", deprecated)));
    }

    private static CheckResult ExceptionsCurrent(IReadOnlyList<Finding> findings)
    {
        var unaccepted = findings.Count(f => f.State == FindingStates.NoFix);
        var accepted = findings.Count(f => f.State == FindingStates.Accepted);
        return new(AppCheckIds.ExceptionsCurrent, unaccepted == 0 ? Outcomes.Pass : Outcomes.Fail,
            unaccepted == 0
                ? accepted == 0 ? "No known vulnerability is left in place." : $"Each of the {accepted} vulnerabilities left in place has an in-date risk acceptance."
                : $"{unaccepted} known vulnerabilities have no fix and no in-date risk acceptance.",
            Counts(("noFixUnaccepted", unaccepted), ("accepted", accepted)));
    }

    /// <summary>The lowest listed fix above the version, else the lowest listed.</summary>
    internal static string? LowestFix(string version, IReadOnlyList<string> fixedIn) =>
        fixedIn.Where(f => VersionOrder.Instance.Compare(f, version) > 0).Order(VersionOrder.Instance).FirstOrDefault()
        ?? fixedIn.Order(VersionOrder.Instance).FirstOrDefault();

    private static int StateOrder(string state) => state switch
    {
        FindingStates.Overdue => 0,
        FindingStates.NoFix => 1,
        FindingStates.InWindow => 2,
        _ => 3,
    };

    private static Dictionary<string, long> Counts(params (string Name, long Value)[] counts) =>
        counts.ToDictionary(c => c.Name, c => c.Value, StringComparer.Ordinal);

}
