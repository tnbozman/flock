using Flock.BuildingBlocks.Events;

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
}

/// <summary>Stable error codes the Agents module returns. Documented in <c>docs/errors.md</c>.</summary>
public static class AgentsErrors
{
    /// <summary>The note is empty, too long, about nothing or about two things, or cites malformed evidence.</summary>
    public const string InvalidNote = "agents.invalid-note";

    /// <summary>The note is about a request flock doesn't have.</summary>
    public const string UnknownRequest = "agents.unknown-request";
}
