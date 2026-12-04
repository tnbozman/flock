using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Agents.Contracts;
using Flock.Modules.Agents.Data;
using Flock.Modules.Agents.Services;
using Flock.Modules.Intake.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Flock.Modules.Agents.Tests;

/// <summary>Notes advise the people who decide: plain text, about one thing, stored once however often they're sent.</summary>
public sealed class NoteServiceTests : IAsyncLifetime
{
    private static readonly NoteAuthor Agent = new("keycloak:dev", "Dev", Guid.NewGuid(), "flock agent");
    private static readonly NoteAuthor Person = new("keycloak:lead", "Lead", null, null);
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero));
    private readonly RecordingPublisher _events = new();
    private readonly Guid _request = Guid.NewGuid();
    private AgentsDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new AgentsDbContext(new DbContextOptionsBuilder<AgentsDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private NoteService Service() => new(new NoteRepository(_db), new Requests(_request), _events, _clock, NullLogger<NoteService>.Instance);

    [Fact]
    public async Task A_note_sent_twice_with_the_same_key_is_stored_and_announced_once()
    {
        var note = new AddNote(_request, null, "Looks fine.", ["GHSA-1"], "evt-1");

        var first = (await Service().AddAsync(note, Agent, CancellationToken.None)).Value!;
        var again = (await Service().AddAsync(note with { Text = "Changed my mind." }, Agent, CancellationToken.None)).Value!;

        Assert.True(first.Created);
        Assert.False(again.Created);
        Assert.Equal((first.Note.Id, "Looks fine."), (again.Note.Id, again.Note.Text));
        var added = Assert.Single(_events.Published.OfType<NoteAdded>());
        Assert.Equal(("flock agent", "Dev", _request), (added.AgentName, added.AuthorName, added.RequestId!.Value));
    }

    [Fact]
    public async Task The_same_key_from_someone_else_is_another_note()
    {
        await Service().AddAsync(new AddNote(_request, null, "One.", null, "evt-1"), Agent, CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await Service().AddAsync(new AddNote(_request, null, "Two.", null, "evt-1"), Person, CancellationToken.None);

        var notes = (await Service().ListAsync(_request, null, CancellationToken.None)).Value!;

        Assert.Equal(["One.", "Two."], notes.Select(n => n.Text));
        Assert.Equal([true, false], notes.Select(n => n.Agent));
    }

    [Fact]
    public async Task A_note_on_a_version_is_found_by_its_package_url()
    {
        await Service().AddAsync(new AddNote(null, "pkg:npm/%40types/node@22.0.0", "Types only.", null, null), Person, CancellationToken.None);

        var notes = (await Service().ListAsync(null, "pkg:npm/@types/node@22.0.0", CancellationToken.None)).Value!;

        Assert.Equal("Types only.", Assert.Single(notes).Text);
    }

    [Theory]
    [InlineData(null, null, "text")]
    [InlineData("both", "pkg:npm/a@1.0.0", "text")]
    [InlineData(null, "pkg:npm/a", "text")]
    [InlineData(null, "not a purl", "text")]
    [InlineData(null, "pkg:npm/a@1.0.0", "   ")]
    public async Task A_note_is_about_one_thing_and_says_something(string? request, string? purl, string text)
    {
        var result = await Service().AddAsync(new AddNote(request is null ? null : _request, purl, text, null, null), Person, CancellationToken.None);

        Assert.Equal(AgentsErrors.InvalidNote, result.Error!.Code);
    }

    [Fact]
    public async Task A_note_is_plain_text_of_at_most_4000_characters()
    {
        var tooLong = await Service().AddAsync(new AddNote(_request, null, new string('a', 4001), null, null), Person, CancellationToken.None);
        var cleaned = (await Service().AddAsync(new AddNote(_request, null, "  line one\r\nline two\u0007\u001b[31m <b>bold</b>  ", null, null), Person, CancellationToken.None)).Value!;

        Assert.Equal(AgentsErrors.InvalidNote, tooLong.Error!.Code);
        Assert.Equal("line one\nline two[31m <b>bold</b>", cleaned.Note.Text);
    }

    [Fact]
    public async Task Evidence_ids_are_short_and_few()
    {
        var spaced = await Service().AddAsync(new AddNote(_request, null, "x", ["two words"], null), Person, CancellationToken.None);
        var many = await Service().AddAsync(new AddNote(_request, null, "x", [.. Enumerable.Range(0, 11).Select(i => $"e{i}")], null), Person, CancellationToken.None);

        Assert.Equal(AgentsErrors.InvalidNote, spaced.Error!.Code);
        Assert.Equal(AgentsErrors.InvalidNote, many.Error!.Code);
    }

    [Fact]
    public async Task A_note_on_an_unknown_request_is_refused()
    {
        var result = await Service().AddAsync(new AddNote(Guid.NewGuid(), null, "x", null, null), Person, CancellationToken.None);

        Assert.Equal(AgentsErrors.UnknownRequest, result.Error!.Code);
    }

    /// <summary>Knows one request.</summary>
    private sealed class Requests(Guid known) : ISender
    {
        public Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            request is GetRequest get && get.Id == known
                ? Task.FromResult((TResponse)(object)new RequestDetail(
                    new RequestSummary(known, "npm", "app", "why", "keycloak:dev", "Dev", DateTimeOffset.UnixEpoch, RequestStatus.Pending, 1, 1, 0), [], [], null, null, null, null))
                : Task.FromResult(default(TResponse)!);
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
