using Flock.BuildingBlocks.Mediator;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.BuildingBlocks.Tests;

public sealed class SenderTests
{
    private sealed record Ping(string Message) : IRequest<string>;

    private sealed class PingHandler : IRequestHandler<Ping, string>
    {
        public Task<string> HandleAsync(Ping request, CancellationToken cancellationToken) =>
            Task.FromResult("pong: " + request.Message);
    }

    private sealed record Unhandled : IRequest<int>;

    private static ISender BuildSender()
    {
        var services = new ServiceCollection()
            .AddFlockMediator()
            .AddRequestHandler<Ping, string, PingHandler>();
        return services.BuildServiceProvider().CreateScope().ServiceProvider.GetRequiredService<ISender>();
    }

    [Fact]
    public async Task Sends_request_to_its_registered_handler()
    {
        var reply = await BuildSender().SendAsync(new Ping("hello"));

        Assert.Equal("pong: hello", reply);
    }

    [Fact]
    public async Task Fails_clearly_when_no_handler_is_registered()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => BuildSender().SendAsync(new Unhandled()));

        Assert.Contains(nameof(Unhandled), ex.Message, StringComparison.Ordinal);
    }
}
