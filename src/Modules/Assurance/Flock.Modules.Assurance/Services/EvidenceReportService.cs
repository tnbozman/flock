using System.Globalization;
using System.Text.Json.Nodes;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Data;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Assurance.Services;

/// <summary>What a report covers: the whole flock, or a portfolio or application and what's inside it.</summary>
public sealed record ReportScope(string Kind, string? Key, string? Name);

/// <summary>
/// Whether every day of the period was sealed. <c>Expected</c> counts from the first day flock ever sealed (or the
/// period's start, if later), and is 0 until flock has sealed a day; <c>BrokenLinks</c> are sealed days that don't
/// name the sealed day before them.
/// </summary>
public sealed record ReportContinuity(int Expected, int Sealed, IReadOnlyList<string> Missing, IReadOnlyList<string> BrokenLinks);

/// <summary>One check across the period: on how many days it passed, failed or was left to a person.</summary>
public sealed record ReportCheck(string Id, int Passed, int Failed, int Manual, string? LastFailed, string? LastFailedObservation);

/// <summary>One day: its outcomes and counts. <c>Sealed</c> says whether the signed enterprise day exists.</summary>
public sealed record ReportDay(string Date, bool Sealed, int Passed, int Failed, int Manual, IReadOnlyList<string> FailedChecks, IReadOnlyDictionary<string, long> Counts);

/// <summary>
/// One product, as a board reads it: its five checks, how many fixes are late or waiting, and how late the oldest is.
/// </summary>
public sealed record ReportProduct(
    string Key,
    string Name,
    string? Portfolio,
    string Criticality,
    bool InternetFacing,
    string Source,
    IReadOnlyDictionary<string, string> Checks,
    int Overdue,
    int InWindow,
    int NoFix,
    int Accepted,
    int Unsupported,
    int? OldestOverdueDays);

/// <summary>
/// The products roll-up: how many applications are inside their patch windows, the oldest late fix, and accepted
/// risks by the criticality of the application that carries them.
/// </summary>
public sealed record ReportPortfolio(int Applications, int WithinWindow, int Overdue, int? OldestOverdueDays, IReadOnlyDictionary<string, int> AcceptedByCriticality);

/// <summary>
/// The committee and board report (schema <c>flock.evidence.report/v1</c>): over a period, each check's record,
/// whether every day was sealed, the day-by-day counts, and one line per product. Computed when asked, unsigned:
/// the sealed days are the signed record.
/// </summary>
public sealed record EvidenceReport(
    string Schema,
    string Instance,
    string From,
    string To,
    ReportScope Scope,
    DateTimeOffset GeneratedAt,
    ReportContinuity Continuity,
    IReadOnlyList<ReportCheck> Checks,
    IReadOnlyDictionary<string, long> Totals,
    IReadOnlyList<ReportDay> Days,
    ReportPortfolio Portfolio,
    IReadOnlyList<ReportProduct> Products,
    string? ProductsUnavailable);

/// <summary>Builds the committee and board report.</summary>
public interface IEvidenceReportService
{
    /// <summary>
    /// The report for <paramref name="from"/> to <paramref name="to"/> (the last 30 finished days unless asked), for
    /// the whole flock or a <paramref name="group"/>. Fails with <see cref="AssuranceErrors.InvalidDate"/> or
    /// <see cref="AssuranceErrors.GroupNotFound"/>.
    /// </summary>
    Task<Result<EvidenceReport>> BuildAsync(string? from, string? to, string? group, CancellationToken cancellationToken);
}

internal sealed class EvidenceReportService(
    IEvidenceRepository evidence,
    IEvidenceService days,
    IGroupRepository groups,
    IProductService products,
    IOptions<AssuranceOptions> options,
    TimeProvider clock) : IEvidenceReportService
{
    public const string Schema = "flock.evidence.report/v1";
    private const int DefaultDays = 30;
    private const int MaxDays = 400;

    /// <summary>A group's days are evaluated one by one (they aren't sealed), so its period is shorter.</summary>
    private const int MaxScopedDays = 92;

    public async Task<Result<EvidenceReport>> BuildAsync(string? from, string? to, string? group, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        DateOnly last = today.AddDays(-1), first = default;
        if ((to is not null && !TryDate(to, out last)) || (from is not null && !TryDate(from, out first)))
        {
            return InvalidPeriod();
        }

        last = last >= today ? today.AddDays(-1) : last;
        first = from is null ? last.AddDays(1 - DefaultDays) : first;
        var all = await groups.ListAsync(cancellationToken);
        GroupRecord? scoped = null;
        if (!string.IsNullOrWhiteSpace(group))
        {
            scoped = all.FirstOrDefault(g => string.Equals(g.Key, group, StringComparison.Ordinal));
            if (scoped is null)
            {
                return new Error(AssuranceErrors.GroupNotFound, $"There's no group {group}.");
            }
        }

        // Evidence begins on the first day flock sealed: days before it aren't missing, they were never flock's.
        var firstSealed = await evidence.FirstDayAsync(cancellationToken);
        if (from is null && firstSealed is not null && TryDate(firstSealed, out var begins) && begins > first)
        {
            first = begins;
        }

        var span = last.DayNumber - first.DayNumber + 1;
        if (span < 1 || span > (scoped is null ? MaxDays : MaxScopedDays) || last < today.AddDays(-options.Value.RetentionDays))
        {
            return InvalidPeriod(scoped is null ? MaxDays : MaxScopedDays);
        }

        var sealedDays = (await evidence.DaysAsync(Text(first), Text(last), cancellationToken)).ToDictionary(d => d.Date, StringComparer.Ordinal);
        var reportDays = new List<ReportDay>();
        var predicates = new List<(string Date, JsonObject Predicate)>();
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            var date = Text(day);
            var isSealed = sealedDays.TryGetValue(date, out var record);
            JsonObject? predicate = null;
            if (scoped is not null)
            {
                var checks = await days.ChecksAsync(date, scoped.Key, null, cancellationToken);
                predicate = checks.IsSuccess ? checks.Value : null;
            }
            else if (isSealed)
            {
                predicate = JsonNode.Parse(record!.Statement)?["predicate"] as JsonObject;
            }

            if (predicate is null)
            {
                reportDays.Add(new ReportDay(date, isSealed, 0, 0, 0, [], new Dictionary<string, long>()));
                continue;
            }

            predicates.Add((date, predicate));
            var outcomes = (predicate["checks"] as JsonArray ?? []).Select(c => (Id: c!["id"]!.GetValue<string>(), Outcome: c["outcome"]!.GetValue<string>())).ToList();
            reportDays.Add(new ReportDay(
                date,
                isSealed,
                outcomes.Count(o => o.Outcome == Outcomes.Pass),
                outcomes.Count(o => o.Outcome == Outcomes.Fail),
                outcomes.Count(o => o.Outcome == Outcomes.Manual),
                [.. outcomes.Where(o => o.Outcome == Outcomes.Fail).Select(o => o.Id)],
                Counts(predicate["counts"] as JsonObject)));
        }

        var (portfolio, productLines, unavailable) = await ProductsAsync(all, scoped, cancellationToken);
        return new EvidenceReport(
            Schema,
            options.Value.Instance,
            Text(first),
            Text(last),
            new ReportScope(scoped is null ? "enterprise" : scoped.Kind.ToLowerInvariant(), scoped?.Key, scoped?.Name),
            clock.GetUtcNow(),
            firstSealed is null ? new ReportContinuity(0, 0, [], []) : Continuity(first, last, sealedDays),
            ChecksOver(predicates),
            Totals(reportDays),
            reportDays,
            portfolio,
            productLines,
            unavailable);
    }

    private static ReportContinuity Continuity(DateOnly first, DateOnly last, Dictionary<string, SealedDayRecord> sealedDays)
    {
        var missing = new List<string>();
        var broken = new List<string>();
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            if (!sealedDays.TryGetValue(Text(day), out var record))
            {
                missing.Add(Text(day));
            }
            else if (sealedDays.TryGetValue(Text(day.AddDays(-1)), out var before) && !string.Equals(record.PreviousSha256, before.Sha256, StringComparison.Ordinal))
            {
                broken.Add(record.Date);
            }
        }

        return new ReportContinuity(last.DayNumber - first.DayNumber + 1, sealedDays.Count, missing, broken);
    }

    private static List<ReportCheck> ChecksOver(List<(string Date, JsonObject Predicate)> predicates)
    {
        var tally = new Dictionary<string, (int Pass, int Fail, int Manual, string? LastFailed, string? Observation)>(StringComparer.Ordinal);
        foreach (var (date, predicate) in predicates)
        {
            foreach (var check in predicate["checks"] as JsonArray ?? [])
            {
                var id = check!["id"]!.GetValue<string>();
                var (pass, fail, manual, lastFailed, observation) = tally.GetValueOrDefault(id);
                tally[id] = check["outcome"]!.GetValue<string>() switch
                {
                    Outcomes.Pass => (pass + 1, fail, manual, lastFailed, observation),
                    Outcomes.Fail => (pass, fail + 1, manual, date, check["observation"]?.GetValue<string>()),
                    _ => (pass, fail, manual + 1, lastFailed, observation),
                };
            }
        }

        var order = CheckIds.All.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i, StringComparer.Ordinal);
        return [.. tally.OrderBy(t => order.GetValueOrDefault(t.Key, int.MaxValue)).ThenBy(t => t.Key, StringComparer.Ordinal)
            .Select(t => new ReportCheck(t.Key, t.Value.Pass, t.Value.Fail, t.Value.Manual, t.Value.LastFailed, t.Value.Observation))];
    }

    private static SortedDictionary<string, long> Totals(List<ReportDay> reportDays)
    {
        var totals = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var (name, value) in reportDays.SelectMany(d => d.Counts))
        {
            totals[name] = totals.GetValueOrDefault(name) + value;
        }

        return totals;
    }

    /// <summary>Every application in scope, evaluated now, and the roll-up.</summary>
    private async Task<(ReportPortfolio, List<ReportProduct>, string?)> ProductsAsync(IReadOnlyList<GroupRecord> all, GroupRecord? scoped, CancellationToken cancellationToken)
    {
        var applications = all.Where(g => g.Kind == nameof(GroupKind.Application) && (scoped is null || Within(g, scoped.Key, all))).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        var lines = new List<ReportProduct>();
        var now = clock.GetUtcNow();
        foreach (var app in applications)
        {
            var status = await products.StatusAsync(app.Key, cancellationToken);
            if (!status.IsSuccess)
            {
                if (status.Error!.Code == AssuranceErrors.AdvisoriesUnavailable)
                {
                    return (new ReportPortfolio(applications.Count, 0, 0, null, new Dictionary<string, int>()), [], status.Error.Message);
                }

                continue;
            }

            var s = status.Value!;
            var overdue = s.Findings.Where(f => f.State == FindingStates.Overdue && f.Due is not null).ToList();
            lines.Add(new ReportProduct(
                s.Key,
                s.Name,
                app.ParentKey,
                s.Criticality,
                s.InternetFacing,
                s.Source,
                s.Checks.ToDictionary(c => c.Id, c => c.Outcome, StringComparer.Ordinal),
                s.Summary.Overdue,
                s.Summary.InWindow,
                s.Summary.NoFix,
                s.Summary.Accepted,
                (int)(s.Checks.FirstOrDefault(c => c.Id == AppCheckIds.NoUnsupportedComponents)?.Counts.Where(c => c.Key is "lost" or "deprecated").Sum(c => c.Value) ?? 0),
                overdue.Count == 0 ? null : overdue.Max(f => (int)(now - f.Due!.Value).TotalDays)));
        }

        var accepted = lines.Where(l => l.Accepted > 0).GroupBy(l => l.Criticality, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Accepted), StringComparer.Ordinal);
        var portfolio = new ReportPortfolio(
            lines.Count,
            lines.Count(l => l.Overdue == 0),
            lines.Sum(l => l.Overdue),
            lines.Max(l => l.OldestOverdueDays),
            accepted);
        return (portfolio, lines, null);
    }

    /// <summary>True when <paramref name="group"/> is <paramref name="key"/> or sits somewhere inside it.</summary>
    private static bool Within(GroupRecord group, string key, IReadOnlyList<GroupRecord> all)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = group; current is not null && seen.Add(current.Key); current = all.FirstOrDefault(g => g.Key == current.ParentKey))
        {
            if (current.Key == key)
            {
                return true;
            }
        }

        return false;
    }

    private static SortedDictionary<string, long> Counts(JsonObject? counts)
    {
        var result = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var (name, value) in counts ?? [])
        {
            if (value is JsonValue v && v.TryGetValue<long>(out var n))
            {
                result[name] = n;
            }
        }

        return result;
    }

    private Error InvalidPeriod(int max = MaxDays) =>
        new(AssuranceErrors.InvalidDate, $"Give from and to as yyyy-MM-dd, finished days within the last {options.Value.RetentionDays}, from no later than to, at most {max} days apart.");

    private static bool TryDate(string text, out DateOnly day) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    private static string Text(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
