using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;

namespace Flock.Modules.Agents.Contracts;

/// <summary>
/// Someone added a note to a request or a package version: an agent (through an agent token) or a person. A note
/// advises; it decides nothing. The event is thin: it carries who wrote it and where, never the note's text, which
/// readers fetch from <c>GET /api/v1/notes</c>.
/// </summary>
/// <param name="NoteId">The note.</param>
/// <param name="RequestId">The request it's about, or null.</param>
/// <param name="Purl">The package version it's about, or null.</param>
/// <param name="AuthorId">Whom it was written as: a person (<c>provider:subject</c>) or a team (<c>flock-team:id</c>).</param>
/// <param name="AuthorName">Their name, as flock shows it.</param>
/// <param name="AgentName">For a note an agent wrote, the agent token's name; null for a person's note.</param>
/// <param name="Evidence">The evidence ids the note cites, such as advisory ids.</param>
public sealed record NoteAdded(Guid NoteId, Guid? RequestId, string? Purl, string AuthorId, string AuthorName, string? AgentName, IReadOnlyList<string> Evidence)
    : IIntegrationEvent
{
    public static string EventType => "flock.agents.note-added.v1";

    public string Subject => RequestId?.ToString() ?? Purl ?? NoteId.ToString();

    /// <summary>True when the note carries a draft risk assessment for a cyber lead to start from.</summary>
    public bool Draft { get; init; }
}

/// <summary>
/// A risk assessment drafted for a cyber lead (by an agent or a person), carried on a note about one version. It is
/// only ever a starting point: nothing is accepted until a cyber lead edits it, or not, and records it themselves.
/// </summary>
/// <param name="AdvisoryIds">The advisories it proposes to accept: ones that affect the version, never malware.</param>
/// <param name="Rationale">Why the risk might be acceptable, for the cyber lead to check and rewrite.</param>
/// <param name="Days">How long it proposes the acceptance lasts.</param>
public sealed record AssessmentDraft(IReadOnlyList<string> AdvisoryIds, string Rationale, int Days);

/// <summary>
/// A drafted assessment and the note that carries it: whom it was written as (<c>AuthorName</c>) and, for an agent's
/// draft, the agent token's name (<c>AgentName</c>).
/// </summary>
public sealed record DraftView(Guid NoteId, string Purl, AssessmentDraft Draft, string AuthorName, string? AgentName, DateTimeOffset CreatedAt)
{
    /// <summary>Who drafted it, as the audit trail names them: "Dana (agent: flock agent)" or "Dana".</summary>
    public string DraftedBy => AgentName is null ? AuthorName : $"{AuthorName} (agent: {AgentName})";
}

/// <summary>Asks the Agents module for the draft a note carries. Null when there's no such note, or it carries no draft.</summary>
public sealed record GetAssessmentDraft(Guid NoteId) : IRequest<DraftView?>;

/// <summary>Stable error codes the Agents module returns. Documented in <c>docs/errors.md</c>.</summary>
public static class AgentsErrors
{
    /// <summary>The note is empty, too long, about nothing or about two things, or cites malformed evidence.</summary>
    public const string InvalidNote = "agents.invalid-note";

    /// <summary>The note is about a request flock doesn't have.</summary>
    public const string UnknownRequest = "agents.unknown-request";

    /// <summary>
    /// The draft assessment isn't one a cyber lead could record: it isn't about one version, names an advisory that
    /// doesn't affect it or reports malware, or its rationale or length is out of bounds.
    /// </summary>
    public const string InvalidDraft = "agents.invalid-draft";
}
