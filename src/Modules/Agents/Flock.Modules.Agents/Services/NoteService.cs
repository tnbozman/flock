using System.Security.Claims;
using System.Text;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Agents.Contracts;
using Flock.Modules.Agents.Data;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Agents.Services;

/// <summary>A note to add: about a request or a package version (exactly one), in plain text.</summary>
/// <param name="RequestId">The request it's about.</param>
/// <param name="Purl">The package version it's about, such as <c>pkg:npm/left-pad@1.3.0</c>.</param>
/// <param name="Text">Up to 4,000 characters of plain text.</param>
/// <param name="Evidence">Up to 10 ids of the evidence it cites, such as advisory ids or signal codes.</param>
/// <param name="IdempotencyKey">An agent passes the id of the event it acts on, so the same note twice is stored once.</param>
/// <param name="Draft">A draft risk assessment for a cyber lead to start from. Only on a note about one version.</param>
public sealed record AddNote(Guid? RequestId, string? Purl, string? Text, IReadOnlyList<string>? Evidence, string? IdempotencyKey, AssessmentDraft? Draft = null);

/// <summary>
/// A note as flock shows it. <c>Agent</c> is true for a note an agent wrote: <c>AgentName</c> is its token's name and
/// <c>AuthorName</c> the person or team it acts for.
/// </summary>
public sealed record NoteView(
    Guid Id,
    Guid? RequestId,
    string? Purl,
    string Text,
    IReadOnlyList<string> Evidence,
    string AuthorId,
    string AuthorName,
    bool Agent,
    string? AgentName,
    DateTimeOffset CreatedAt,
    AssessmentDraft? Draft = null);

/// <summary>A note and whether this call stored it (false when the same note was already there).</summary>
public sealed record NoteResult(NoteView Note, bool Created);

/// <summary>Who writes a note: a person, or an agent token acting for a person or a team.</summary>
public sealed record NoteAuthor(string Id, string Name, Guid? AgentTokenId, string? AgentName)
{
    public static NoteAuthor From(ClaimsPrincipal principal)
    {
        var person = PersonRef.From(principal);
        if (principal.FindFirst(FlockClaimTypes.Agent)?.Value is not { } token || !Guid.TryParse(token, out var tokenId))
        {
            return new NoteAuthor(person.Id, person.Name, null, null);
        }

        // An agent's name reads "Dana (agent: flock agent)"; the note shows the agent and whom it acts for apart.
        var agent = principal.FindFirst(FlockClaimTypes.AgentName)?.Value ?? "agent";
        var suffix = $" (agent: {agent})";
        var actsFor = person.Name.EndsWith(suffix, StringComparison.Ordinal) ? person.Name[..^suffix.Length] : person.Name;
        return new NoteAuthor(person.Id, actsFor, tokenId, agent);
    }
}

/// <summary>Notes: what agents (and people) add to a request or a version to help the people who decide.</summary>
public interface INoteService
{
    Task<Result<NoteResult>> AddAsync(AddNote note, NoteAuthor author, CancellationToken cancellationToken);

    /// <summary>The notes on a request, or on a package version, oldest first.</summary>
    Task<Result<IReadOnlyList<NoteView>>> ListAsync(Guid? requestId, string? purl, CancellationToken cancellationToken);

    /// <summary>The draft assessment a note carries, or null.</summary>
    Task<DraftView?> GetDraftAsync(Guid noteId, CancellationToken cancellationToken);
}

internal sealed partial class NoteService(
    INoteRepository repository,
    ISender sender,
    IEventPublisher events,
    TimeProvider clock,
    ILogger<NoteService> logger) : INoteService
{
    public const string EventSource = "/flock/agents";
    public const int MaxLength = 4000;
    public const int MaxEvidence = 10;

    public async Task<Result<NoteResult>> AddAsync(AddNote note, NoteAuthor author, CancellationToken cancellationToken)
    {
        var about = About(note.RequestId, note.Purl);
        if (!about.IsSuccess)
        {
            return about.Error!;
        }

        var text = Clean(note.Text);
        if (text.Length == 0 || text.Length > MaxLength)
        {
            return new Error(AgentsErrors.InvalidNote, $"A note is 1 to {MaxLength} characters of plain text.");
        }

        var evidence = (note.Evidence ?? []).Select(e => e.Trim()).Where(e => e.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (evidence.Count > MaxEvidence || evidence.Any(e => e.Length > 200 || e.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))))
        {
            return new Error(AgentsErrors.InvalidNote, $"A note cites up to {MaxEvidence} evidence ids, each up to 200 characters with no spaces.");
        }

        var key = note.IdempotencyKey?.Trim();
        if (key is { Length: > 200 })
        {
            return new Error(AgentsErrors.InvalidNote, "The idempotency key is up to 200 characters.");
        }

        if (note.RequestId is { } requestId && await sender.SendAsync(new GetRequest(requestId), cancellationToken) is null)
        {
            return new Error(AgentsErrors.UnknownRequest, "flock has no such request.");
        }

        AssessmentDraft? draft = null;
        if (note.Draft is not null)
        {
            var checkedDraft = await CheckDraftAsync(note.Draft, about.Value, cancellationToken);
            if (!checkedDraft.IsSuccess)
            {
                return checkedDraft.Error!;
            }

            draft = checkedDraft.Value;
        }

        var id = Guid.NewGuid();
        var record = new NoteRecord
        {
            Id = id,
            RequestId = note.RequestId,
            Purl = about.Value,
            Text = text,
            Evidence = string.Join(' ', evidence),
            AuthorId = author.Id,
            AuthorName = author.Name,
            AgentTokenId = author.AgentTokenId,
            AgentName = author.AgentName,
            IdempotencyKey = string.IsNullOrEmpty(key) ? id.ToString() : key,
            CreatedAt = clock.GetUtcNow(),
            DraftAdvisoryIds = draft is null ? null : string.Join(' ', draft.AdvisoryIds),
            DraftRationale = draft?.Rationale,
            DraftDays = draft?.Days,
        };
        var (stored, created) = await repository.AddOnceAsync(record, cancellationToken);
        if (created)
        {
            var where = stored.RequestId is { } on ? on.ToString() : stored.Purl!;
            LogAdded(logger, stored.Id, where, author.Id, author.AgentName ?? "-");
            await events.PublishAsync(EventSource, new NoteAdded(stored.Id, stored.RequestId, stored.Purl, stored.AuthorId, stored.AuthorName, stored.AgentName, evidence) { Draft = stored.DraftDays is not null }, cancellationToken);
        }
        else
        {
            LogRepeat(logger, stored.Id, author.Id);
        }

        return new NoteResult(View(stored), created);
    }

    public async Task<Result<IReadOnlyList<NoteView>>> ListAsync(Guid? requestId, string? purl, CancellationToken cancellationToken)
    {
        var about = About(requestId, purl);
        if (!about.IsSuccess)
        {
            return about.Error!;
        }

        var notes = requestId is { } id
            ? await repository.ForRequestAsync(id, cancellationToken)
            : await repository.ForPurlAsync(about.Value!, cancellationToken);
        return notes.Select(View).ToList();
    }

    public async Task<DraftView?> GetDraftAsync(Guid noteId, CancellationToken cancellationToken) =>
        await repository.GetAsync(noteId, cancellationToken) is { Purl: { } purl } note && Draft(note) is { } draft
            ? new DraftView(note.Id, purl, draft, note.AuthorName, note.AgentName, note.CreatedAt)
            : null;

    /// <summary>
    /// Holds a draft to what a cyber lead could record: about one version, only advisories that affect it now and
    /// none that report malware, a rationale and a length within the assessment rules. A draft decides nothing, but
    /// one that couldn't be recorded would only mislead.
    /// </summary>
    private async Task<Result<AssessmentDraft>> CheckDraftAsync(AssessmentDraft draft, string? purl, CancellationToken cancellationToken)
    {
        if (purl is null || !PackageUrl.TryParse(purl, out var version))
        {
            return new Error(AgentsErrors.InvalidDraft, "A draft assessment is about one package version: put it on a note about that version, not on a request.");
        }

        var rules = await sender.SendAsync(new GetAssessmentRules(), cancellationToken);
        var rationale = Clean(draft.Rationale);
        if (rationale.Length < rules.MinRationale || rationale.Length > MaxLength)
        {
            return new Error(AgentsErrors.InvalidDraft, $"A draft's rationale is {rules.MinRationale} to {MaxLength} characters of plain text.");
        }

        if (draft.Days < 1 || draft.Days > rules.MaxDays)
        {
            return new Error(AgentsErrors.InvalidDraft, $"A draft proposes 1 to {rules.MaxDays} days.");
        }

        var ids = (draft.AdvisoryIds ?? []).Select(i => i.Trim()).Where(i => i.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count is 0 or > MaxEvidence)
        {
            return new Error(AgentsErrors.InvalidDraft, $"A draft names 1 to {MaxEvidence} advisories to accept.");
        }

        var found = await sender.SendAsync(new FindAdvisories(version.Type, [new AdvisoryQuery(version.FullName, version.Version!)]), cancellationToken);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var affecting = found.Value!.SelectMany(v => v.Advisories).ToList();
        if (ids.FirstOrDefault(id => affecting.All(a => a.Id != id)) is { } unknown)
        {
            return new Error(AgentsErrors.InvalidDraft, $"{unknown} doesn't affect {purl}. A draft names only advisories flock shows for the version.");
        }

        if (affecting.FirstOrDefault(a => a.Malicious && ids.Contains(a.Id)) is { } malware)
        {
            return new Error(AgentsErrors.InvalidDraft, $"{malware.Id} reports {purl} as malware, which can't be risk-accepted, so there's nothing to draft.");
        }

        return new AssessmentDraft(ids, rationale, draft.Days);
    }

    private static AssessmentDraft? Draft(NoteRecord n) =>
        n.DraftDays is { } days && n.DraftRationale is { } rationale
            ? new AssessmentDraft((n.DraftAdvisoryIds ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries), rationale, days)
            : null;

    /// <summary>The canonical package URL a note is about, or null for a request; an error unless exactly one is given.</summary>
    private static Result<string?> About(Guid? requestId, string? purl)
    {
        if ((requestId is null) == string.IsNullOrWhiteSpace(purl))
        {
            return new Error(AgentsErrors.InvalidNote, "Say what the note is about: a request or a package version (pkg:<type>/<name>@<version>), not both.");
        }

        if (requestId is not null)
        {
            return Result<string?>.Success(null);
        }

        return PackageUrl.TryParse(purl, out var parsed) && parsed.Version is not null && purl!.Length <= 512
            ? parsed.ToString()
            : new Error(AgentsErrors.InvalidNote, "The package URL must look like pkg:<type>/<name>@<version>.");
    }

    /// <summary>Plain text: line breaks and tabs kept, every other control character dropped, trimmed.</summary>
    internal static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var c in text.ReplaceLineEndings("\n"))
        {
            if (c is '\n' or '\t' || !char.IsControl(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString().Trim();
    }

    private static NoteView View(NoteRecord n) => new(
        n.Id, n.RequestId, n.Purl, n.Text, n.Evidence.Split(' ', StringSplitOptions.RemoveEmptyEntries), n.AuthorId, n.AuthorName, n.AgentTokenId is not null, n.AgentName, n.CreatedAt, Draft(n));

    [LoggerMessage(EventId = 11001, Level = LogLevel.Information, Message = "Note {NoteId} added to {About} by {AuthorId} (agent {Agent})")]
    private static partial void LogAdded(ILogger logger, Guid noteId, string about, string authorId, string agent);

    [LoggerMessage(EventId = 11002, Level = LogLevel.Debug, Message = "Note {NoteId} from {AuthorId} was sent again; it is stored once")]
    private static partial void LogRepeat(ILogger logger, Guid noteId, string authorId);
}
