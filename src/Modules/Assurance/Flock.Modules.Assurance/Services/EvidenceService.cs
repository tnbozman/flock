using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Data;
using Flock.Modules.Assurance.Integration;
using Flock.Modules.Catalogue.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Assurance.Services;

/// <summary>A sealed day in a list: enough to decide whether to fetch the signed file (only when something changed, plus monthly).</summary>
public sealed record SealedDaySummary(string Date, string Sha256, string? PreviousSha256, int Passed, int Failed, bool Changed, string KeyId, DateTimeOffset SealedAt);

/// <summary>Whether evidence can be sealed, and the latest sealed day.</summary>
public sealed record EvidenceStatus(
    string Schema,
    string PredicateType,
    string Instance,
    int RetentionDays,
    bool SigningConfigured,
    bool SigningEphemeral,
    string? KeyId,
    SealedDaySummary? Latest);

/// <summary>
/// The governance evidence: each UTC day's checks, sealed once the day is over, signed and chained to the day
/// before. Scoped views (a group, a project) are computed from the same facts on request, unsigned.
/// </summary>
public interface IEvidenceService
{
    Task<EvidenceStatus> StatusAsync(CancellationToken cancellationToken);

    Task<Result<IReadOnlyList<SealedDaySummary>>> DaysAsync(string? from, string? to, CancellationToken cancellationToken);

    /// <summary>The checks for a day, in the published schema (<c>flock.evidence.checks/v1</c>), as JSON.</summary>
    Task<Result<JsonObject>> ChecksAsync(string date, string? group, string? project, CancellationToken cancellationToken);

    /// <summary>The signed DSSE envelope for a sealed day, exactly as stored.</summary>
    Task<Result<string>> EnvelopeAsync(string date, CancellationToken cancellationToken);

    /// <summary>Seals every finished day not sealed yet, oldest first. Returns how many were sealed.</summary>
    Task<int> SealDueAsync(CancellationToken cancellationToken);

    /// <summary>Deletes facts and sealed days past the retention period.</summary>
    Task<int> PurgeAsync(CancellationToken cancellationToken);
}

internal sealed partial class EvidenceService(
    IEvidenceRepository repository,
    IGroupService groups,
    IEvidenceSigner signer,
    ISender sender,
    IEventPublisher events,
    IOptions<AssuranceOptions> options,
    TimeProvider clock,
    ILogger<EvidenceService> logger) : IEvidenceService
{
    public const string Schema = "flock.evidence.checks/v1";
    public const string PredicateType = "https://github.com/tnbozman/flock/blob/main/docs/evidence.md#governance-day-v1";
    public const string StatementType = "https://in-toto.io/Statement/v1";
    public const string PayloadType = "application/vnd.in-toto+json";
    private const long Day = 86_400_000;
    private const int MaxDaysListed = 400;
    private static readonly string[] PolicyKinds = [FactKinds.PolicyChanged, FactKinds.PolicyObserved];

    public async Task<EvidenceStatus> StatusAsync(CancellationToken cancellationToken) =>
        new(Schema, PredicateType, options.Value.Instance, options.Value.RetentionDays, signer.IsConfigured, signer.IsEphemeral, signer.KeyId,
            await repository.LatestDayAsync(cancellationToken) is { } latest ? Summary(latest) : null);

    public async Task<Result<IReadOnlyList<SealedDaySummary>>> DaysAsync(string? from, string? to, CancellationToken cancellationToken)
    {
        var today = Today();
        DateOnly last = today.AddDays(-1), first = today.AddDays(-90);
        if ((to is not null && !TryDate(to, out last)) || (from is not null && !TryDate(from, out first)) || first > last || last.DayNumber - first.DayNumber >= MaxDaysListed)
        {
            return new Error(AssuranceErrors.InvalidDate, $"Give from and to as yyyy-MM-dd, from no later than to, at most {MaxDaysListed} days apart.");
        }

        return Result<IReadOnlyList<SealedDaySummary>>.Success(
            [.. (await repository.DaysAsync(Text(first), Text(last), cancellationToken)).Select(Summary)]);
    }

    public async Task<Result<JsonObject>> ChecksAsync(string date, string? group, string? project, CancellationToken cancellationToken)
    {
        if (!TryDate(date, out var day) || day > Today() || day < Today().AddDays(-options.Value.RetentionDays))
        {
            return InvalidDate();
        }

        EvidenceScope scope;
        if (!string.IsNullOrWhiteSpace(group))
        {
            var projects = await groups.ProjectsOfAsync(group, cancellationToken);
            if (!projects.IsSuccess)
            {
                return projects.Error!;
            }

            scope = new EvidenceScope("group", group, projects.Value!.ToHashSet(StringComparer.Ordinal));
        }
        else if (!string.IsNullOrWhiteSpace(project))
        {
            scope = new EvidenceScope("project", project.Trim(), new HashSet<string>([project.Trim()], StringComparer.Ordinal));
        }
        else
        {
            scope = EvidenceScope.Enterprise;
            if (await repository.DayAsync(Text(day), cancellationToken) is { } sealedDay)
            {
                var predicate = JsonNode.Parse(sealedDay.Statement)!["predicate"]!.DeepClone().AsObject();
                predicate["sealed"] = true;
                predicate["sha256"] = sealedDay.Sha256;
                return predicate;
            }
        }

        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var (_, end) = Bounds(day);
        var evaluation = await EvaluateAsync(day, scope, Math.Min(end, now + 1), now, cancellationToken);
        var view = Predicate(day, scope, evaluation, null);
        view["sealed"] = false;
        view["final"] = end <= now;
        return view;
    }

    public async Task<Result<string>> EnvelopeAsync(string date, CancellationToken cancellationToken)
    {
        if (!TryDate(date, out var day))
        {
            return InvalidDate();
        }

        return await repository.DayAsync(Text(day), cancellationToken) is { } sealedDay
            ? sealedDay.Envelope
            : new Error(AssuranceErrors.DayNotSealed, $"{Text(day)} isn't sealed: it isn't over yet, it's past the retention period, or flock has no signing key.");
    }

    public async Task<int> SealDueAsync(CancellationToken cancellationToken)
    {
        if (!signer.IsConfigured)
        {
            return 0;
        }

        var today = Today();
        var latest = await repository.LatestDayAsync(cancellationToken);
        DateOnly next;
        if (latest is not null)
        {
            next = DateOnly.ParseExact(latest.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(1);
        }
        else if (await repository.FirstFactAtAsync(cancellationToken) is { } firstMs)
        {
            next = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(firstMs).UtcDateTime);
        }
        else
        {
            return 0;
        }

        next = Max(next, today.AddDays(-options.Value.RetentionDays));
        var sealedCount = 0;
        var previous = latest;
        for (var day = next; day < today; day = day.AddDays(1))
        {
            var sealedDay = await SealAsync(day, previous, cancellationToken);
            if (sealedDay is null)
            {
                break; // another replica is sealing; it will carry on
            }

            previous = sealedDay;
            sealedCount++;
        }

        return sealedCount;
    }

    public async Task<int> PurgeAsync(CancellationToken cancellationToken)
    {
        var cutoff = Today().AddDays(-options.Value.RetentionDays);
        var text = Text(cutoff);
        var removed = await repository.PurgeAsync(Bounds(cutoff).Start, text, cancellationToken);
        if (removed > 0)
        {
            LogPurged(logger, removed, text);
        }

        return removed;
    }

    private async Task<SealedDayRecord?> SealAsync(DateOnly day, SealedDayRecord? previous, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var (_, end) = Bounds(day);
        var evaluation = await EvaluateAsync(day, EvidenceScope.Enterprise, end, now, cancellationToken);
        var predicate = Predicate(day, EvidenceScope.Enterprise, evaluation, previous);
        var statement = new JsonObject
        {
            ["_type"] = StatementType,
            ["subject"] = new JsonArray(new JsonObject
            {
                ["name"] = $"flock/{options.Value.Instance}/governance-day/{Text(day)}",
                ["digest"] = new JsonObject { ["sha256"] = Canonical.Sha256(Canonical.Json(predicate)) },
            }),
            ["predicateType"] = PredicateType,
            ["predicate"] = predicate,
        };
        var bytes = Encoding.UTF8.GetBytes(Canonical.Json(statement));
        var text = Encoding.UTF8.GetString(bytes);
        var sha = Canonical.Sha256(text);
        var envelope = signer.Sign(PayloadType, bytes);
        var outcomes = evaluation.Checks.ToDictionary(c => c.Id, c => c.Outcome, StringComparer.Ordinal);
        var record = new SealedDayRecord
        {
            Date = Text(day),
            Statement = text,
            Envelope = envelope.ToJsonString(),
            Sha256 = sha,
            PreviousSha256 = previous?.Sha256,
            KeyId = signer.KeyId!,
            Passed = evaluation.Checks.Count(c => c.Outcome == Outcomes.Pass),
            Failed = evaluation.Checks.Count(c => c.Outcome == Outcomes.Fail),
            Changed = previous is null || !SameOutcomes(previous, outcomes),
            SealedAtMs = now,
        };
        if (!await repository.AddDayAsync(record, cancellationToken))
        {
            return null;
        }

        var failed = evaluation.Checks.Where(c => c.Outcome == Outcomes.Fail).Select(c => c.Id).ToList();
        LogSealed(logger, record.Date, record.Passed, record.Failed, sha);
        await events.PublishAsync(GroupService.EventSource, new DaySealed(record.Date, sha, record.Passed, record.Failed, record.Changed, failed), cancellationToken);
        return record;
    }

    /// <summary>Gathers a day's facts, in scope, and evaluates its checks as they stood at <paramref name="asOfMs"/>.</summary>
    private async Task<Evaluation> EvaluateAsync(DateOnly day, EvidenceScope scope, long endMs, long asOfMs, CancellationToken cancellationToken)
    {
        var (start, _) = Bounds(day);
        var facts = await repository.FactsAsync(start, endMs, cancellationToken);
        var requestIds = facts.Where(f => f.Kind is FactKinds.TreeApproved or FactKinds.TreeRejected).Select(f => f.Subject)
            .Concat(facts.Where(f => f.Kind == FactKinds.VersionsChanged).Select(RequestOf).OfType<string>())
            .ToList();
        var submissions = (await repository.SubmissionsAsync(requestIds, cancellationToken))
            .GroupBy(f => f.Subject, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // A decision handled before its submission was recorded takes the submission's projects now.
        var inScope = facts.Select(f => f.Projects.Length == 0 && (f.Kind == FactKinds.VersionsChanged ? RequestOf(f) : f.Kind is FactKinds.TreeApproved or FactKinds.TreeRejected ? f.Subject : null) is { } request
                && submissions.TryGetValue(request, out var submitted)
                ? WithProjects(f, submitted.Projects)
                : f)
            .Where(scope.Includes)
            .ToList();

        var lostPurls = inScope.Where(f => f.Kind == FactKinds.UpstreamMissing).Select(f => f.Subject).Distinct(StringComparer.Ordinal).ToList();
        var input = new EvaluationInput(
            day,
            start,
            endMs,
            asOfMs,
            inScope,
            await repository.FactsOfKindsBeforeAsync(PolicyKinds, asOfMs + 1, cancellationToken),
            await repository.ProfilesBeforeAsync(asOfMs + 1, cancellationToken),
            await repository.FactsOfKindsBeforeAsync([FactKinds.PersonDeprovisioned], endMs, cancellationToken),
            submissions,
            await StillInFlockAsync(lostPurls, cancellationToken));
        return CheckEvaluator.Evaluate(input, options.Value);
    }

    private async Task<IReadOnlySet<string>> StillInFlockAsync(IReadOnlyList<string> purls, CancellationToken cancellationToken)
    {
        var keys = purls.Select(p => PackageUrl.TryParse(p, out var parsed) && parsed.Version is { } v ? (Purl: p, Key: new PackageKey(parsed.Type, parsed.FullName, v)) : default)
            .Where(k => k.Purl is not null)
            .ToList();
        if (keys.Count == 0)
        {
            return new HashSet<string>();
        }

        var states = await sender.SendAsync(new GetVersionStates([.. keys.Select(k => k.Key)]), cancellationToken);
        var approved = states.Where(s => s.State == PackageState.Approved).Select(s => s.Package).ToHashSet();
        return keys.Where(k => approved.Contains(k.Key)).Select(k => k.Purl).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The day's evidence in the published schema: what is signed, and what the checks endpoint returns.</summary>
    private JsonObject Predicate(DateOnly day, EvidenceScope scope, Evaluation evaluation, SealedDayRecord? previous)
    {
        var checks = new JsonArray();
        foreach (var check in evaluation.Checks)
        {
            var counts = new JsonObject();
            foreach (var (name, value) in check.Counts.OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                counts[name] = value;
            }

            checks.Add(new JsonObject { ["id"] = check.Id, ["outcome"] = check.Outcome, ["observation"] = check.Observation, ["counts"] = counts });
        }

        var dayCounts = new JsonObject();
        foreach (var (name, value) in evaluation.Counts.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            dayCounts[name] = value;
        }

        return new JsonObject
        {
            ["schema"] = Schema,
            ["instance"] = options.Value.Instance,
            ["date"] = Text(day),
            ["scope"] = new JsonObject { ["kind"] = scope.Kind, ["key"] = scope.Key },
            ["policy"] = new JsonObject { ["sha256"] = evaluation.PolicySha256 },
            ["riskProfile"] = new JsonObject { ["sha256"] = evaluation.ProfileSha256 },
            ["summary"] = new JsonObject
            {
                ["passed"] = evaluation.Checks.Count(c => c.Outcome == Outcomes.Pass),
                ["failed"] = evaluation.Checks.Count(c => c.Outcome == Outcomes.Fail),
                ["manual"] = evaluation.Checks.Count(c => c.Outcome == Outcomes.Manual),
            },
            ["checks"] = checks,
            ["counts"] = dayCounts,
            ["previous"] = previous is null ? null : new JsonObject { ["date"] = previous.Date, ["sha256"] = previous.Sha256 },
        };
    }

    private static bool SameOutcomes(SealedDayRecord previous, Dictionary<string, string> outcomes)
    {
        var before = JsonNode.Parse(previous.Statement)?["predicate"]?["checks"]?.AsArray()
            .ToDictionary(c => c!["id"]!.GetValue<string>(), c => c!["outcome"]!.GetValue<string>(), StringComparer.Ordinal) ?? [];
        return before.Count == outcomes.Count && before.All(b => outcomes.TryGetValue(b.Key, out var now) && now == b.Value);
    }

    private static EvidenceFactRecord WithProjects(EvidenceFactRecord f, string projects) => new()
    {
        Id = f.Id,
        Kind = f.Kind,
        Subject = f.Subject,
        Actor = f.Actor,
        Projects = projects,
        Data = f.Data,
        OccurredAtMs = f.OccurredAtMs,
    };

    private static string? RequestOf(EvidenceFactRecord f) => JsonNode.Parse(f.Data)?["requestId"]?.GetValue<string>();

    private static SealedDaySummary Summary(SealedDayRecord d) =>
        new(d.Date, d.Sha256, d.PreviousSha256, d.Passed, d.Failed, d.Changed, d.KeyId, DateTimeOffset.FromUnixTimeMilliseconds(d.SealedAtMs));

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    private static (long Start, long End) Bounds(DateOnly day)
    {
        var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeMilliseconds();
        return (start, start + Day);
    }

    private static bool TryDate(string text, out DateOnly day) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    private static string Text(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    private Error InvalidDate() => new(AssuranceErrors.InvalidDate, $"Give a date as yyyy-MM-dd, no later than today and within the last {options.Value.RetentionDays} days.");

    [LoggerMessage(EventId = 12030, Level = LogLevel.Information, Message = "Sealed {Date}: {Passed} passed, {Failed} failed, sha256 {Sha256}")]
    private static partial void LogSealed(ILogger logger, string date, int passed, int failed, string sha256);

    [LoggerMessage(EventId = 12031, Level = LogLevel.Information, Message = "Removed {Count} evidence records from before {Cutoff}")]
    private static partial void LogPurged(ILogger logger, int count, string cutoff);
}
