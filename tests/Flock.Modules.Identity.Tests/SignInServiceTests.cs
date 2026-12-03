using Flock.BuildingBlocks.Events;
using Flock.Modules.Identity.Authentication;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Identity.Data;
using Flock.Modules.Identity.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Flock.Modules.Identity.Tests;

public sealed class SignInServiceTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
    private readonly RecordingPublisher _events = new();
    private IdentityDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private SignInService Service(params IdentityProvider[] providers) =>
        new(new IdentityProviderRegistry(providers), new UserRepository(_db), new AccessTokenRepository(_db), new TeamRepository(_db), _events, _clock, NullLogger<SignInService>.Instance);

    private static SignedInPerson Alice(string name = "Alice") =>
        new("keycloak", "kc-123", "alice@example.com", name, [FlockRoles.TeamLead], []);

    [Fact]
    public async Task First_sign_in_registers_the_person_and_announces_it()
    {
        var profile = await Service().RecordSignInAsync(Alice(), CancellationToken.None);

        Assert.Equal("Alice", profile.DisplayName);
        Assert.Equal([FlockRoles.TeamLead], profile.Roles);
        var registered = Assert.Single(_events.Published.OfType<UserRegistered>());
        Assert.Equal(profile.Id, registered.UserId);
        Assert.Equal("flock.identity.user-registered.v1", UserRegistered.EventType);
    }

    [Fact]
    public async Task Later_sign_ins_update_the_person_without_registering_again()
    {
        var first = await Service().RecordSignInAsync(Alice(), CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(1));

        var second = await Service().RecordSignInAsync(Alice("Alice Shepherd"), CancellationToken.None);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal("Alice Shepherd", second.DisplayName);
        Assert.Single(_events.Published);
        var stored = await _db.Users.AsNoTracking().SingleAsync();
        Assert.Equal(_clock.GetUtcNow(), stored.LastSeenAt);
        Assert.True(stored.FirstSeenAt < stored.LastSeenAt);
    }

    [Fact]
    public async Task The_same_subject_at_two_providers_is_two_people()
    {
        await Service().RecordSignInAsync(Alice(), CancellationToken.None);
        await Service().RecordSignInAsync(Alice() with { Provider = "entra" }, CancellationToken.None);

        Assert.Equal(2, await _db.Users.CountAsync());
    }

    [Fact]
    public void Providers_are_offered_to_the_web_app_with_public_settings_only()
    {
        var entra = IdentityProvider.From("entra", new IdentityProviderOptions
        {
            Kind = IdentityProviderKind.Entra,
            TenantId = "11111111-1111-1111-1111-111111111111",
            ClientId = "22222222-2222-2222-2222-222222222222",
        });

        var offered = Assert.Single(Service(entra).GetProviders());

        Assert.Equal("entra", offered.Name);
        Assert.Equal("entra", offered.Kind);
        Assert.Equal(entra.Issuer, offered.Authority);
        Assert.Equal(entra.ClientId, offered.ClientId);
    }

    private sealed class RecordingPublisher : IEventPublisher
    {
        public List<object> Published { get; } = [];

        public Task PublishAsync<TEvent>(string source, TEvent data, CancellationToken cancellationToken = default)
            where TEvent : IIntegrationEvent
        {
            Published.Add(data);
            return Task.CompletedTask;
        }
    }
}
