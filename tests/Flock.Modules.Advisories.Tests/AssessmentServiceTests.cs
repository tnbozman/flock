using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Services;
using Flock.Modules.Agents.Contracts;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Identity.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Advisories.Tests;

/// <summary>The vet check: a cyber lead accepts an advisory's risk for a while, with a reason. Malware is never accepted.</summary>
public sealed class AssessmentServiceTests : Feeds
{
    private static readonly PersonRef Cyber = new("keycloak:cyber", "Cy");
    private const string Why = "Only runs in our build container, never on user input.";

    private Task<Result<AssessmentView>> Assess(string purl, int days = 30, string rationale = Why, params string[] ids) =>
        Assessments().RecordAsync(new RecordAssessment(purl, ids, rationale, days), Cyber, CancellationToken.None);

    [Fact]
    public async Task Accepting_every_severe_advisory_releases_the_version_until_the_assessment_runs_out()
    {
        var result = await Assess("pkg:npm/left-pad@1.1.3");

        var view = result.Value!;
        Assert.Equal(["GHSA-f1ck-kev0-0001"], view.AdvisoryIds);
        Assert.Equal((Clock.GetUtcNow().AddDays(30), true, "Cy"), (view.ExpiresAt, view.Live, view.AssessedBy));
        var accept = Assert.Single(Sender.Sent.OfType<AcceptRisk>());
        Assert.Equal((new PackageKey("npm", "left-pad", "1.1.3"), Clock.GetUtcNow().AddDays(30), "keycloak:cyber"), (accept.Package, accept.Until, accept.ActorId));
        var accepted = Assert.IsType<RiskAccepted>(Assert.Single(Events.Published));
        Assert.Equal(("left-pad", "1.1.3", view.Id), (accepted.Name, accepted.Version, accepted.AssessmentId));
        Assert.Equal(1, await Db.Assessments.CountAsync());
    }

    [Fact]
    public async Task Accepting_a_mild_advisory_leaves_the_fold_alone()
    {
        var result = await Assess("pkg:npm/%40types/node@22.1.0");

        Assert.True(result.IsSuccess);
        Assert.Empty(Sender.Sent.OfType<AcceptRisk>());
        Assert.IsType<RiskAccepted>(Assert.Single(Events.Published));
    }

    [Fact]
    public async Task Malware_cant_be_risk_accepted()
    {
        var result = await Assess("pkg:npm/left-pad@0.0.9");

        Assert.Equal(AdvisoryErrors.MalwareCantBeAccepted, result.Error!.Code);
        Assert.Empty(Sender.Sent.OfType<AcceptRisk>());
        Assert.Empty(await Db.Assessments.ToListAsync());
    }

    [Fact]
    public async Task There_is_nothing_to_accept_on_a_clean_version() =>
        Assert.Equal(AdvisoryErrors.NothingToAssess, (await Assess("pkg:npm/left-pad@1.3.0")).Error!.Code);

    [Fact]
    public async Task Only_advisories_that_affect_the_version_can_be_accepted() =>
        Assert.Equal(AdvisoryErrors.UnknownAdvisory, (await Assess("pkg:npm/left-pad@1.1.3", ids: "GHSA-f1ck-mod0-0002")).Error!.Code);

    [Theory]
    [InlineData(0, Why)]
    [InlineData(181, Why)]
    [InlineData(30, "fine")]
    public async Task An_assessment_needs_a_real_reason_and_a_limited_life(int days, string rationale) =>
        Assert.Equal(AdvisoryErrors.InvalidAssessment, (await Assess("pkg:npm/left-pad@1.1.3", days, rationale)).Error!.Code);

    [Fact]
    public async Task The_fold_refusing_means_nothing_is_recorded()
    {
        Sender.Answer<AcceptRisk, Result<PackageState>>(_ => new Error(CatalogueErrors.MissingHash, "no hash"));

        var result = await Assess("pkg:npm/left-pad@1.1.3");

        Assert.Equal(CatalogueErrors.MissingHash, result.Error!.Code);
        Assert.Empty(await Db.Assessments.ToListAsync());
        Assert.Empty(Events.Published);
    }

    [Fact]
    public async Task Without_the_feeds_nothing_can_be_assessed()
    {
        Upstream.Throws("/v1/querybatch");

        Assert.Equal(AdvisoryErrors.Unavailable, (await Assess("pkg:npm/left-pad@1.1.3")).Error!.Code);
    }

    [Fact]
    public async Task Assessments_are_listed_newest_first_and_show_when_they_ran_out()
    {
        await Assess("pkg:npm/left-pad@1.1.3", days: 1);
        Clock.Advance(TimeSpan.FromDays(2));
        await Assess("pkg:npm/%40types/node@22.1.0");

        var all = await Assessments().ListAsync(null, CancellationToken.None);
        var leftPad = await Assessments().ListAsync("pkg:npm/left-pad", CancellationToken.None);

        Assert.Equal(["pkg:npm/%40types/node@22.1.0", "pkg:npm/left-pad@1.1.3"], all.Select(a => a.Purl));
        Assert.False(Assert.Single(leftPad).Live);
    }

    [Theory]
    [InlineData(30, Why, true)]
    [InlineData(14, Why, false)]
    [InlineData(30, "Only runs in our build container; checked the call sites myself.", false)]
    public async Task Starting_from_a_draft_records_who_drafted_it_and_whether_the_cyber_lead_changed_it(int days, string rationale, bool asDrafted)
    {
        var note = Guid.NewGuid();
        Sender.Answer<GetAssessmentDraft, DraftView?>(get => get.NoteId == note
            ? new DraftView(note, "pkg:npm/left-pad@1.1.3", new AssessmentDraft(["GHSA-f1ck-kev0-0001"], Why, 30), "Dana", "flock agent", Clock.GetUtcNow())
            : null);

        var view = (await Assessments().RecordAsync(new RecordAssessment("pkg:npm/left-pad@1.1.3", ["GHSA-f1ck-kev0-0001"], rationale, days, note), Cyber, CancellationToken.None)).Value!;

        Assert.Equal(("Dana (agent: flock agent)", asDrafted, "Cy"), (view.DraftedBy, view.AsDrafted, view.AssessedBy));
        var accepted = Assert.IsType<RiskAccepted>(Assert.Single(Events.Published));
        Assert.Equal(("Dana (agent: flock agent)", (bool?)asDrafted), (accepted.DraftedBy, accepted.AsDrafted));
    }

    [Fact]
    public async Task A_draft_for_another_version_or_none_at_all_is_refused()
    {
        var note = Guid.NewGuid();
        Sender.Answer<GetAssessmentDraft, DraftView?>(get => get.NoteId == note
            ? new DraftView(note, "pkg:npm/left-pad@1.3.0", new AssessmentDraft(["GHSA-f1ck-kev0-0001"], Why, 30), "Dana", "flock agent", Clock.GetUtcNow())
            : null);

        var other = await Assessments().RecordAsync(new RecordAssessment("pkg:npm/left-pad@1.1.3", null, Why, 30, note), Cyber, CancellationToken.None);
        var none = await Assessments().RecordAsync(new RecordAssessment("pkg:npm/left-pad@1.1.3", null, Why, 30, Guid.NewGuid()), Cyber, CancellationToken.None);

        Assert.Equal(AdvisoryErrors.UnknownDraft, other.Error!.Code);
        Assert.Equal(AdvisoryErrors.UnknownDraft, none.Error!.Code);
        Assert.Empty(await Db.Assessments.ToListAsync());
    }
}
