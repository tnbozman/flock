using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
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
        public Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) => request switch
        {
            GetRequest get when get.Id == known => Task.FromResult((TResponse)(object)new RequestDetail(
                new RequestSummary(known, "npm", "app", "why", "keycloak:dev", "Dev", DateTimeOffset.UnixEpoch, RequestStatus.Pending, 1, 1, 0), [], [], null, null, null, null)),
            GetAssessmentRules => Task.FromResult((TResponse)(object)new AssessmentRules(180, 20)),
            FindAdvisories find => Task.FromResult((TResponse)(object)Result<IReadOnlyList<VersionAdvisories>>.Success(
                [new VersionAdvisories(find.Versions[0].Name, find.Versions[0].Version, find.Versions[0].Name == "lodash" ? [Lodash, Malware] : [])])),
            _ => Task.FromResult(default(TResponse)!),
        };
    }

    private static readonly Advisory Lodash = new("GHSA-35jh-r3h4-6jhm", [], "Command injection in template", AdvisorySeverity.High, false, false, null, ["4.17.21"], "https://osv.dev/GHSA-35jh-r3h4-6jhm");

    private static readonly Advisory Malware = new("MAL-2026-1", [], "Malicious code", AdvisorySeverity.Critical, true, false, null, [], "https://osv.dev/MAL-2026-1");

    private const string Rationale = "Only server-side templates we write ourselves reach _.template; no user input does.";

    [Fact]
    public async Task A_draft_assessment_on_a_version_is_kept_with_its_note_and_announced_as_a_draft()
    {
        var note = new AddNote(null, "pkg:npm/lodash@4.17.20", "Draft for the cyber lead.", ["GHSA-35jh-r3h4-6jhm"], "evt-9", new AssessmentDraft([" GHSA-35jh-r3h4-6jhm "], Rationale, 30));

        var added = (await Service().AddAsync(note, Agent, CancellationToken.None)).Value!;
        var draft = await Service().GetDraftAsync(added.Note.Id, CancellationToken.None);

        Assert.Equal(["GHSA-35jh-r3h4-6jhm"], added.Note.Draft!.AdvisoryIds);
        Assert.Equal((Rationale, 30), (added.Note.Draft.Rationale, added.Note.Draft.Days));
        Assert.True(Assert.Single(_events.Published.OfType<NoteAdded>()).Draft);
        Assert.Equal(("pkg:npm/lodash@4.17.20", "Dev (agent: flock agent)"), (draft!.Purl, draft.DraftedBy));
    }

    [Fact]
    public async Task A_note_without_a_draft_has_none_to_start_from()
    {
        var added = (await Service().AddAsync(new AddNote(null, "pkg:npm/lodash@4.17.20", "Just a note.", null, null), Agent, CancellationToken.None)).Value!;

        Assert.Null(added.Note.Draft);
        Assert.Null(await Service().GetDraftAsync(added.Note.Id, CancellationToken.None));
        Assert.Null(await Service().GetDraftAsync(Guid.NewGuid(), CancellationToken.None));
    }

    public static TheoryData<string, string?, Guid?, string[], string, int> BadDrafts => new()
    {
        { "on a request, not a version", null, Guid.Empty, ["GHSA-35jh-r3h4-6jhm"], Rationale, 30 },
        { "an advisory that doesn't affect it", "pkg:npm/lodash@4.17.20", null, ["GHSA-made-up"], Rationale, 30 },
        { "malware", "pkg:npm/lodash@4.17.20", null, ["MAL-2026-1"], Rationale, 30 },
        { "no advisories", "pkg:npm/lodash@4.17.20", null, [], Rationale, 30 },
        { "a rationale too short", "pkg:npm/lodash@4.17.20", null, ["GHSA-35jh-r3h4-6jhm"], "fine", 30 },
        { "too long", "pkg:npm/lodash@4.17.20", null, ["GHSA-35jh-r3h4-6jhm"], Rationale, 181 },
        { "no time at all", "pkg:npm/lodash@4.17.20", null, ["GHSA-35jh-r3h4-6jhm"], Rationale, 0 },
    };

    [Theory]
    [MemberData(nameof(BadDrafts))]
    public async Task A_draft_a_cyber_lead_couldnt_record_is_refused_and_nothing_is_stored(string why, string? purl, Guid? request, string[] advisories, string rationale, int days)
    {
        var note = new AddNote(request is null ? null : _request, purl, "Draft.", null, null, new AssessmentDraft(advisories, rationale, days));

        var result = await Service().AddAsync(note, Agent, CancellationToken.None);

        Assert.True(result.Error?.Code == AgentsErrors.InvalidDraft, why);
        Assert.Empty(_events.Published);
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
