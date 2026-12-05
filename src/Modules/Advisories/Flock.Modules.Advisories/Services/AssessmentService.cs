using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Data;
using Flock.Modules.Advisories.Integration;
using Flock.Modules.Agents.Contracts;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Identity.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Advisories.Services;

/// <summary>
/// A cyber lead's risk assessment of one version.
/// </summary>
/// <param name="Purl">The version, such as <c>pkg:npm/left-pad@1.3.0</c>.</param>
/// <param name="AdvisoryIds">The advisories accepted. Empty means every advisory affecting it now.</param>
/// <param name="Rationale">Why the risk is acceptable: not reachable, mitigated, no fix yet and needed, and so on.</param>
/// <param name="Days">How long the acceptance lasts, from 1 to <see cref="AdvisoriesOptions.MaxAssessmentDays"/>.</param>
/// <param name="DraftNoteId">
/// The note carrying the draft the cyber lead started from, if any. The assessment is still theirs: the draft only
/// lets the audit trail show who drafted it and whether they changed it.
/// </param>
public sealed record RecordAssessment(string Purl, IReadOnlyList<string>? AdvisoryIds, string Rationale, int Days, Guid? DraftNoteId = null);

/// <summary>An assessment as the web app shows it.</summary>
public sealed record AssessmentView(
    Guid Id,
    string Purl,
    IReadOnlyList<string> AdvisoryIds,
    string Rationale,
    string AssessedBy,
    DateTimeOffset At,
    DateTimeOffset ExpiresAt,
    bool Live,
    string? DraftedBy = null,
    bool? AsDrafted = null);

/// <summary>Risk assessments: the vet check. Only cyber leads record them; agents never do.</summary>
public interface IAssessmentService
{
    Task<Result<AssessmentView>> RecordAsync(RecordAssessment assessment, PersonRef assessor, CancellationToken cancellationToken);

    Task<IReadOnlyList<AssessmentView>> ListAsync(string? purl, CancellationToken cancellationToken);

    /// <summary>The limits an assessment keeps to.</summary>
    AssessmentRules Rules { get; }
}

internal sealed partial class AssessmentService(
    IAdvisoryService advisories,
    IAssessmentRepository repository,
    ISender sender,
    IEventPublisher events,
    TimeProvider clock,
    IOptions<AdvisoriesOptions> options,
    ILogger<AssessmentService> logger) : IAssessmentService
{
    private const int MinimumRationale = 20;
    private const int ListLimit = 200;

    public AssessmentRules Rules => new(options.Value.MaxAssessmentDays, MinimumRationale);

    public async Task<Result<AssessmentView>> RecordAsync(RecordAssessment assessment, PersonRef assessor, CancellationToken cancellationToken)
    {
        if (!PackageUrl.TryParse(assessment.Purl, out var purl) || purl.Version is null)
        {
            return new Error(AdvisoryErrors.InvalidPurl, "The purl must look like pkg:<type>/<name>@<version>.");
        }

        var rationale = assessment.Rationale?.Trim() ?? string.Empty;
        if (rationale.Length is < MinimumRationale or > 4000)
        {
            return new Error(AdvisoryErrors.InvalidAssessment,
                $"Say why the risk is acceptable in {MinimumRationale} to 4,000 characters: not reachable, mitigated, or needed with no fix yet.");
        }

        var maxDays = options.Value.MaxAssessmentDays;
        if (assessment.Days < 1 || assessment.Days > maxDays)
        {
            return new Error(AdvisoryErrors.InvalidAssessment, $"An assessment lasts from 1 to {maxDays} days. Assess it again when it runs out.");
        }

        var current = await advisories.ForPurlAsync(purl.ToString(), cancellationToken);
        if (!current.IsSuccess)
        {
            return current.Error!;
        }

        var affecting = current.Value!.Advisories;
        if (affecting.Count == 0)
        {
            return new Error(AdvisoryErrors.NothingToAssess, $"No advisory affects {purl} right now, so there is no risk to accept.");
        }

        var wanted = assessment.AdvisoryIds is { Count: > 0 } ids ? ids.Select(i => i.Trim()).Distinct(StringComparer.Ordinal).ToList() : [.. affecting.Select(a => a.Id)];
        if (wanted.FirstOrDefault(id => affecting.All(a => a.Id != id)) is { } unknown)
        {
            return new Error(AdvisoryErrors.UnknownAdvisory, $"{unknown} doesn't affect {purl}. Assess the advisories flock shows for it.");
        }

        if (affecting.FirstOrDefault(a => a.Malicious && wanted.Contains(a.Id)) is { } malware)
        {
            LogMalwareRefused(logger, assessment.Purl, malware.Id, assessor.Id);
            return new Error(AdvisoryErrors.MalwareCantBeAccepted, $"{malware.Id} reports {purl} as malware. Malware can't be risk-accepted; use another package.");
        }

        DraftView? draft = null;
        if (assessment.DraftNoteId is { } noteId)
        {
            draft = await sender.SendAsync(new GetAssessmentDraft(noteId), cancellationToken);
            if (draft is null || draft.Purl != purl.ToString())
            {
                return new Error(AdvisoryErrors.UnknownDraft, $"flock has no draft assessment {noteId} for {purl}.");
            }
        }

        var now = clock.GetUtcNow();
        var key = purl.ToString();
        var record = new AssessmentRecord
        {
            Id = Guid.NewGuid(),
            Ecosystem = purl.Type,
            Name = purl.FullName,
            Version = purl.Version,
            AdvisoryIds = string.Join(' ', wanted),
            Rationale = rationale,
            AssessorId = assessor.Id,
            AssessorName = assessor.Name,
            At = now,
            ExpiresAt = now.AddDays(assessment.Days),
            DraftNoteId = draft?.NoteId,
            DraftedBy = draft?.DraftedBy,
            AsDrafted = draft is null ? null : AsDrafted(draft.Draft, wanted, rationale, assessment.Days),
        };

        // Once every severe advisory is accepted, a quarantined version may come back, until the earliest
        // acceptance runs out. Milder advisories never quarantine, so accepting them changes nothing in the fold.
        var severe = affecting.Where(a => a.Severe).ToList();
        var uncovered = severe.Where(a => a.Accepted is null && !wanted.Contains(a.Id)).ToList();
        if (severe.Count > 0 && uncovered.Count == 0)
        {
            var until = severe.Select(a => wanted.Contains(a.Id) ? record.ExpiresAt : a.Accepted!.Until).Min();
            var released = await sender.SendAsync(
                new AcceptRisk(new PackageKey(purl.Type, purl.FullName, purl.Version), until, assessor.Id, assessor.Name, rationale), cancellationToken);
            if (!released.IsSuccess)
            {
                return released.Error!;
            }
        }

        await repository.AddAsync(record, cancellationToken);
        LogAssessed(logger, key, record.AdvisoryIds, record.ExpiresAt, assessor.Id);
        await events.PublishAsync(AdvisoryService.EventSource,
            new RiskAccepted(record.Id, purl.Type, purl.FullName, purl.Version, wanted, record.ExpiresAt, assessor.Name) { DraftedBy = record.DraftedBy, AsDrafted = record.AsDrafted }, cancellationToken);
        return View(record, now);
    }

    public async Task<IReadOnlyList<AssessmentView>> ListAsync(string? purl, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (purl is not null && PackageUrl.TryParse(purl, out var parsed))
        {
            return (await repository.ListForAsync(parsed.Type, [parsed.FullName], cancellationToken))
                .Where(a => parsed.Version is null || a.Version == parsed.Version)
                .OrderByDescending(a => a.At)
                .Select(a => View(a, now))
                .ToList();
        }

        return (await repository.ListRecentAsync(ListLimit, cancellationToken)).Select(a => View(a, now)).ToList();
    }

    private static AssessmentView View(AssessmentRecord a, DateTimeOffset now) =>
        new(a.Id, PackageUrl.Create(a.Ecosystem, a.Name, a.Version).ToString(), a.Advisories, a.Rationale, a.AssessorName, a.At, a.ExpiresAt, a.ExpiresAt > now, a.DraftedBy, a.AsDrafted);

    /// <summary>Whether the cyber lead recorded the draft unchanged: the same advisories, rationale and length.</summary>
    internal static bool AsDrafted(AssessmentDraft draft, IReadOnlyCollection<string> accepted, string rationale, int days) =>
        draft.Days == days
        && string.Equals(draft.Rationale.Trim(), rationale.Trim(), StringComparison.Ordinal)
        && draft.AdvisoryIds.ToHashSet(StringComparer.Ordinal).SetEquals(accepted);

    [LoggerMessage(EventId = 7005, Level = LogLevel.Information, Message = "Risk of {Purl} accepted for {Advisories} until {Until} by {Assessor}")]
    private static partial void LogAssessed(ILogger logger, string purl, string advisories, DateTimeOffset until, string assessor);

    [LoggerMessage(EventId = 7006, Level = LogLevel.Warning, Message = "{Assessor} tried to accept {Advisory}, a malware report, for {Purl}")]
    private static partial void LogMalwareRefused(ILogger logger, string purl, string advisory, string assessor);
}
