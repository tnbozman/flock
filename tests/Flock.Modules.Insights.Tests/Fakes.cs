using Flock.BuildingBlocks.Mediator;

namespace Flock.Modules.Insights.Tests;

/// <summary>Answers mediator requests with whatever a test sets up.</summary>
internal sealed class FakeSender : ISender
{
    private readonly Dictionary<Type, Func<object, object?>> _answers = [];

    // Nobody is in a team unless a test says so.
    public FakeSender() => Answer<Flock.Modules.Identity.Contracts.GetTeamsOf, IReadOnlyList<Flock.Modules.Identity.Contracts.TeamRef>>(_ => []);

    public List<object> Sent { get; } = [];

    public FakeSender Answer<TRequest, TResponse>(Func<TRequest, TResponse> answer)
        where TRequest : IRequest<TResponse>
    {
        _answers[typeof(TRequest)] = r => answer((TRequest)r);
        return this;
    }

    public Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        Sent.Add(request);
        return _answers.TryGetValue(request.GetType(), out var answer)
            ? Task.FromResult((TResponse)answer(request)!)
            : Task.FromResult(default(TResponse)!);
    }
}

