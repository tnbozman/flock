using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Data;
using Flock.Modules.Assurance.Services;
using Flock.Modules.Identity.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Flock.Modules.Assurance.Tests;

/// <summary>
/// Sprint 12: groups gather projects into what people report on. Applications hold projects (a shared one can
/// be in several); portfolios hold applications and other portfolios. Admins create them; a team lead manages
/// their own team's applications. Every change is audited through an event.
/// </summary>
public sealed class GroupTests : IAsyncLifetime
{
    private static readonly Guid Payments = Guid.NewGuid();
    private static readonly Guid Cards = Guid.NewGuid();
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeEvents _events = new();
    private readonly FakeSender _sender = new();
    private AssuranceDbContext _db = null!;

    private static readonly GroupActor Admin = new(new PersonRef("keycloak:admin", "Ada Admin"), Administers: true, LeadsTeams: false);
    private static readonly GroupActor PaymentsLead = new(new PersonRef("keycloak:pat", "Pat Lead"), Administers: false, LeadsTeams: true);
    private static readonly GroupActor CardsLead = new(new PersonRef("keycloak:cam", "Cam Lead"), Administers: false, LeadsTeams: true);
    private static readonly GroupActor Developer = new(new PersonRef("keycloak:dev", "Dev"), Administers: false, LeadsTeams: false);

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new AssuranceDbContext(new DbContextOptionsBuilder<AssuranceDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _sender.Answer<GetTeams, IReadOnlyList<TeamRef>>(_ => [new(Payments, "Payments team"), new(Cards, "Cards team")]);
        _sender.Answer<GetTeamsOf, IReadOnlyList<TeamRef>>(q => q.PersonId switch
        {
            "keycloak:pat" => [new(Payments, "Payments team")],
            "keycloak:cam" => [new(Cards, "Cards team")],
            _ => [],
        });
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private GroupService Service() => new(new GroupRepository(_db), _sender, _events, _clock, NullLogger<GroupService>.Instance);

    private static GroupInput App(string key, string name, Guid? team, string? parent = null, params string[] projects) =>
        new(key, name, "application", parent, team, "high", true, ["production"], projects, [$"github.com/acme/{key}"]);

    private static GroupInput Portfolio(string key, string name, string? parent = null) =>
        new(key, name, "portfolio", parent, null, "critical", false, [], [], []);

    [Fact]
    public async Task A_portfolio_counts_each_project_of_its_nested_applications_once()
    {
        var service = Service();
        Assert.True((await service.CreateAsync(Admin, Portfolio("retail", "Retail banking"), default)).IsSuccess);
        Assert.True((await service.CreateAsync(Admin, Portfolio("payments-bu", "Payments", parent: "retail"), default)).IsSuccess);
        var pay = await service.CreateAsync(Admin, App("PAY-001", "Payments API", Payments, "payments-bu", "payments-api", "shared-lib"), default);
        Assert.True(pay.IsSuccess, pay.Error?.Message);
        Assert.True((await service.CreateAsync(Admin, App("cards", "Cards", Cards, "retail", "cards-web", "shared-lib"), default)).IsSuccess);

        var retail = await service.ProjectsOfAsync("retail", default);
        Assert.Equal(["cards-web", "payments-api", "shared-lib"], retail.Value);
        Assert.Equal(["payments-api", "shared-lib"], (await service.ProjectsOfAsync("payments-bu", default)).Value);

        // A shared library is in both applications.
        Assert.Equal(["Cards", "Payments API"], (await service.GroupsOfProjectAsync("shared-lib", default)).Select(g => g.Name));

        var view = pay.Value!;
        Assert.Equal("application", view.Kind);
        Assert.Equal(new GroupOwner(Payments, "Payments team"), view.Owner);
        Assert.Equal(["production"], view.Environments);
        Assert.Equal(["github.com/acme/PAY-001"], view.Repositories);
        Assert.Equal(GroupKind.Application, _events.Published.OfType<GroupChanged>().Single(e => e.Key == "PAY-001").Kind);
        Assert.Contains("added project payments-api", _events.Published.OfType<GroupChanged>().Single(e => e.Key == "PAY-001").Changes);
    }

    [Fact]
    public async Task A_team_lead_manages_their_own_teams_applications_and_nothing_more()
    {
        var service = Service();
        await service.CreateAsync(Admin, Portfolio("retail", "Retail banking"), default);
        await service.CreateAsync(Admin, App("pay", "Payments", Payments, "retail", "payments-api"), default);

        // The payments lead adds a project and marks it critical; the change is audited, with who did it.
        var changed = await service.UpdateAsync(PaymentsLead, "pay", App("pay", "Payments", Payments, "retail", "payments-api", "payments-worker") with { Criticality = "critical" }, default);
        Assert.True(changed.IsSuccess, changed.Error?.Message);
        Assert.Equal(["payments-api", "payments-worker"], changed.Value!.Projects);
        var audited = _events.Published.OfType<GroupChanged>().Last();
        Assert.Equal(("updated", "Pat Lead"), (audited.Change, audited.ChangedBy));
        Assert.Equal(["criticality high -> critical", "added project payments-worker"], audited.Changes);

        // They can't give it to another team or move it, and the cards lead can't touch it at all.
        Assert.Equal(AssuranceErrors.GroupForbidden, (await service.UpdateAsync(PaymentsLead, "pay", App("pay", "Payments", Cards, "retail"), default)).Error!.Code);
        Assert.Equal(AssuranceErrors.GroupForbidden, (await service.UpdateAsync(PaymentsLead, "pay", App("pay", "Payments", Payments, null), default)).Error!.Code);
        Assert.Equal(AssuranceErrors.GroupForbidden, (await service.UpdateAsync(CardsLead, "pay", App("pay", "Payments", Payments, "retail"), default)).Error!.Code);
        Assert.Equal(AssuranceErrors.GroupForbidden, (await service.UpdateAsync(PaymentsLead, "retail", Portfolio("retail", "Retail"), default)).Error!.Code);

        // Only admins create and delete; a developer may only look.
        Assert.Equal(AssuranceErrors.GroupForbidden, (await service.CreateAsync(PaymentsLead, App("x", "X", Payments), default)).Error!.Code);
        Assert.Equal(AssuranceErrors.GroupForbidden, (await service.DeleteAsync(PaymentsLead, "pay", default)).Error!.Code);
        var seen = await service.ListAsync(Developer, default);
        Assert.All(seen, g => Assert.False(g.CanManage));
        Assert.True((await service.ListAsync(PaymentsLead, default)).Single(g => g.Key == "pay").CanManage);
        Assert.False((await service.ListAsync(CardsLead, default)).Single(g => g.Key == "pay").CanManage);
    }

    [Fact]
    public async Task Groups_nest_only_in_portfolios_never_in_themselves()
    {
        var service = Service();
        await service.CreateAsync(Admin, Portfolio("a", "A"), default);
        await service.CreateAsync(Admin, Portfolio("b", "B", parent: "a"), default);
        await service.CreateAsync(Admin, App("app", "App", null, "b", "p"), default);

        Assert.Equal(AssuranceErrors.GroupCycle, (await service.UpdateAsync(Admin, "a", Portfolio("a", "A", parent: "b"), default)).Error!.Code);
        Assert.Equal(AssuranceErrors.GroupCycle, (await service.CreateAsync(Admin, App("other", "Other", null, "app"), default)).Error!.Code);
        Assert.Equal(AssuranceErrors.GroupCycle, (await service.UpdateAsync(Admin, "b", Portfolio("b", "B", parent: "a") with { Kind = "application" }, default)).Error!.Code);
        Assert.Equal(AssuranceErrors.InvalidGroup, (await service.CreateAsync(Admin, Portfolio("c", "C") with { Projects = ["p"] }, default)).Error!.Code);
        Assert.Equal(AssuranceErrors.InvalidGroup, (await service.CreateAsync(Admin, Portfolio("bad key!", "C"), default)).Error!.Code);
        Assert.Equal(AssuranceErrors.InvalidGroup, (await service.CreateAsync(Admin, App("d", "D", Guid.NewGuid()), default)).Error!.Code);
        Assert.Equal(AssuranceErrors.InvalidGroup, (await service.CreateAsync(Admin, App("d", "D", null) with { Criticality = "extreme" }, default)).Error!.Code);
        Assert.Equal(AssuranceErrors.GroupExists, (await service.CreateAsync(Admin, Portfolio("a", "Again"), default)).Error!.Code);

        // A portfolio that still holds groups stays until they move out.
        Assert.Equal(AssuranceErrors.GroupNotEmpty, (await service.DeleteAsync(Admin, "b", default)).Error!.Code);
        Assert.True((await service.DeleteAsync(Admin, "app", default)).IsSuccess);
        Assert.True((await service.DeleteAsync(Admin, "b", default)).IsSuccess);
        Assert.Equal("deleted", _events.Published.OfType<GroupChanged>().Last().Change);
        Assert.Equal(AssuranceErrors.GroupNotFound, (await service.ProjectsOfAsync("b", default)).Error!.Code);
    }
}
