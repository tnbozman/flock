using Microsoft.Extensions.DependencyInjection;

namespace Flock.BuildingBlocks.Mediator;

/// <summary>A request one module sends to another through the integration layer.</summary>
/// <typeparam name="TResponse">What the handler returns.</typeparam>
public interface IRequest<TResponse>;

/// <summary>Handles one request type. Lives in the module that owns the answer.</summary>
public interface IRequestHandler<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    Task<TResponse> HandleAsync(TRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Sends a request to its single handler. Modules depend on this interface and on
/// the other module's <c>.Contracts</c> types only, never on the other module.
/// </summary>
public interface ISender
{
    Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default);
}

/// <summary>Resolves handlers from dependency injection. Kept deliberately small.</summary>
public sealed class Sender(IServiceProvider services) : ISender
{
    public Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var handlerType = typeof(IRequestHandler<,>).MakeGenericType(request.GetType(), typeof(TResponse));
        var handler = services.GetService(handlerType)
            ?? throw new InvalidOperationException($"No handler is registered for {request.GetType().Name}.");
        var method = handlerType.GetMethod(nameof(IRequestHandler<IRequest<TResponse>, TResponse>.HandleAsync))!;
        return (Task<TResponse>)method.Invoke(handler, [request, cancellationToken])!;
    }
}

public static class MediatorServiceCollectionExtensions
{
    /// <summary>Registers the sender. Handlers are registered by each module.</summary>
    public static IServiceCollection AddFlockMediator(this IServiceCollection services)
    {
        services.AddScoped<ISender, Sender>();
        return services;
    }

    /// <summary>Registers one request handler.</summary>
    public static IServiceCollection AddRequestHandler<TRequest, TResponse, THandler>(this IServiceCollection services)
        where TRequest : IRequest<TResponse>
        where THandler : class, IRequestHandler<TRequest, TResponse>
    {
        services.AddScoped<IRequestHandler<TRequest, TResponse>, THandler>();
        return services;
    }
}
