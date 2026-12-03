using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Identity.Services;

namespace Flock.Modules.Identity.Integration;

/// <summary>Answers <see cref="GetTeamsOf"/> for other modules.</summary>
internal sealed class GetTeamsOfHandler(ITeamService teams) : IRequestHandler<GetTeamsOf, IReadOnlyList<TeamRef>>
{
    public Task<IReadOnlyList<TeamRef>> HandleAsync(GetTeamsOf request, CancellationToken cancellationToken)
    {
        var colon = request.PersonId.IndexOf(':', StringComparison.Ordinal);
        return colon <= 0
            ? Task.FromResult<IReadOnlyList<TeamRef>>([])
            : teams.TeamsOfAsync(request.PersonId[..colon], request.PersonId[(colon + 1)..], cancellationToken);
    }
}

/// <summary>Answers <see cref="GetTeamMembers"/> for other modules.</summary>
internal sealed class GetTeamMembersHandler(ITeamService teams) : IRequestHandler<GetTeamMembers, IReadOnlyList<PersonRef>>
{
    public Task<IReadOnlyList<PersonRef>> HandleAsync(GetTeamMembers request, CancellationToken cancellationToken) =>
        teams.MembersAsync(request.TeamIds, cancellationToken);
}
