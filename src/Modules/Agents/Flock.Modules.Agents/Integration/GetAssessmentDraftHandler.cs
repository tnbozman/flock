using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Agents.Contracts;
using Flock.Modules.Agents.Services;

namespace Flock.Modules.Agents.Integration;

/// <summary>Hands the Advisories module the draft a cyber lead started from, so the assessment can say so.</summary>
internal sealed class GetAssessmentDraftHandler(INoteService notes) : IRequestHandler<GetAssessmentDraft, DraftView?>
{
    public Task<DraftView?> HandleAsync(GetAssessmentDraft request, CancellationToken cancellationToken) =>
        notes.GetDraftAsync(request.NoteId, cancellationToken);
}
