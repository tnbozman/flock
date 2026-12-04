using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Services;

namespace Flock.Modules.Assurance.Integration;

/// <summary>Answers <see cref="GetGroupProjects"/> for other modules.</summary>
internal sealed class GetGroupProjectsHandler(IGroupService groups) : IRequestHandler<GetGroupProjects, Result<IReadOnlyList<string>>>
{
    public Task<Result<IReadOnlyList<string>>> HandleAsync(GetGroupProjects request, CancellationToken cancellationToken) =>
        groups.ProjectsOfAsync(request.Key, cancellationToken);
}

/// <summary>Answers <see cref="FindGroupsOfProject"/> for other modules.</summary>
internal sealed class FindGroupsOfProjectHandler(IGroupService groups) : IRequestHandler<FindGroupsOfProject, IReadOnlyList<GroupRef>>
{
    public Task<IReadOnlyList<GroupRef>> HandleAsync(FindGroupsOfProject request, CancellationToken cancellationToken) =>
        groups.GroupsOfProjectAsync(request.Project, cancellationToken);
}
