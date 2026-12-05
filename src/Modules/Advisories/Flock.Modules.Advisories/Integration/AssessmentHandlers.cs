using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Services;

namespace Flock.Modules.Advisories.Integration;

/// <summary>Risk assessments as other modules may read them: the rules a draft keeps to, and what was recorded.</summary>
internal sealed class AssessmentHandlers(IAssessmentService assessments)
    : IRequestHandler<GetAssessmentRules, AssessmentRules>, IRequestHandler<ListAssessments, IReadOnlyList<AssessmentSummary>>
{
    public Task<AssessmentRules> HandleAsync(GetAssessmentRules request, CancellationToken cancellationToken) =>
        Task.FromResult(assessments.Rules);

    public async Task<IReadOnlyList<AssessmentSummary>> HandleAsync(ListAssessments request, CancellationToken cancellationToken) =>
        [.. (await assessments.ListAsync(request.Purl, cancellationToken))
            .Select(a => new AssessmentSummary(a.Id, a.Purl, a.AdvisoryIds, a.Rationale, a.AssessedBy, a.At, a.ExpiresAt, a.Live, a.DraftedBy, a.AsDrafted))];
}
