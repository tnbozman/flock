using Flock.Modules.Identity.Data;
using Flock.Modules.Identity.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Flock.Modules.Identity.Tests;

public sealed class AccessTokenServiceTests : IAsyncLifetime
{
    private static readonly SignedInPerson Dev = new("keycloak", "dev", null, "Dev", ["flock.reader"], []);
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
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

    private AccessTokenService Service() => new(new AccessTokenRepository(_db), new TeamRepository(_db), _clock, NullLogger<AccessTokenService>.Instance);

    [Fact]
    public async Task A_token_works_until_it_expires()
    {
        var created = (await Service().CreateAsync(Dev, "laptop", 7, CancellationToken.None)).Value!;

        _clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromSeconds(1));
        Assert.NotNull(await Service().ValidateAsync(created.Token, CancellationToken.None));

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await Service().ValidateAsync(created.Token, CancellationToken.None));
    }

    [Fact]
    public async Task Only_a_hash_of_the_token_is_stored()
    {
        var created = (await Service().CreateAsync(Dev, "laptop", 30, CancellationToken.None)).Value!;

        var stored = await _db.AccessTokens.AsNoTracking().SingleAsync();
        Assert.NotEqual(created.Token, stored.Hash);
        Assert.DoesNotContain(created.Token, stored.Hash, StringComparison.Ordinal);
        Assert.Equal(64, stored.Hash.Length);
    }

    [Fact]
    public async Task A_token_can_not_make_another()
    {
        var result = await Service().CreateAsync(Dev with { ViaAccessToken = true }, "chain", 30, CancellationToken.None);

        Assert.Equal(AccessTokenErrors.FromToken, result.Error!.Code);
    }

    [Fact]
    public async Task Use_is_recorded_without_a_write_on_every_install()
    {
        var created = (await Service().CreateAsync(Dev, "laptop", 30, CancellationToken.None)).Value!;

        await Service().ValidateAsync(created.Token, CancellationToken.None);
        var first = (await _db.AccessTokens.AsNoTracking().SingleAsync()).LastUsedAt;
        _clock.Advance(TimeSpan.FromMinutes(1));
        await Service().ValidateAsync(created.Token, CancellationToken.None);

        Assert.Equal(_clock.GetUtcNow() - TimeSpan.FromMinutes(1), first);
        Assert.Equal(first, (await _db.AccessTokens.AsNoTracking().SingleAsync()).LastUsedAt);
    }

    [Fact]
    public async Task An_agent_token_carries_its_scopes_and_always_reads()
    {
        var developer = Dev with { Roles = ["flock.developer"] };

        var created = (await Service().CreateAsync(developer, "flock agent", 30, CancellationToken.None, ["note", "request", "note"])).Value!;
        var owner = await Service().ValidateAsync(created.Token, CancellationToken.None);

        Assert.Equal(["read", "request", "note"], created.Scopes);
        Assert.Equal("flock agent", owner!.Agent!.Name);
        Assert.Equal(["read", "request", "note"], owner.Agent.Scopes);
    }

    [Theory]
    [InlineData("approve", AccessTokenErrors.InvalidScope)]
    [InlineData("assess", AccessTokenErrors.InvalidScope)]
    [InlineData("request", AccessTokenErrors.ScopeNotHeld)]
    [InlineData("note", AccessTokenErrors.ScopeNotHeld)]
    public async Task An_agent_token_never_gets_more_than_its_maker_holds(string scope, string error)
    {
        var result = await Service().CreateAsync(Dev, "bot", 30, CancellationToken.None, [scope]);

        Assert.Equal(error, result.Error!.Code);
    }

    [Fact]
    public async Task A_personal_token_is_no_agent()
    {
        var created = (await Service().CreateAsync(Dev, "laptop", 30, CancellationToken.None)).Value!;

        Assert.Null(created.Scopes);
        Assert.Null((await Service().ValidateAsync(created.Token, CancellationToken.None))!.Agent);
    }
}
