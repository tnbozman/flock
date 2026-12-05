using Flock.Agent.Skills;

namespace Flock.Agent.Tests;

public sealed class SkillCatalogTests : IDisposable
{
    private readonly string _custom = Directory.CreateTempSubdirectory("flock-skills-").FullName;

    public void Dispose() => Directory.Delete(_custom, recursive: true);

    private void Write(string name, string frontmatter, string body = "Do the thing.")
    {
        Directory.CreateDirectory(Path.Combine(_custom, name));
        File.WriteAllText(Path.Combine(_custom, name, "SKILL.md"), $"---\nname: {name}\n{frontmatter}\n---\n{body}\n");
    }

    [Fact]
    public async Task The_six_base_skills_ship_with_the_agent_and_each_is_woken_by_its_events()
    {
        var skills = await Agent.Catalog().LoadAsync(CancellationToken.None);
        Assert.Equal(["advisory-heads-up", "assessment-draft", "fix-ready", "quarantine-explainer", "reassessment-draft", "review-summary"], skills.Select(s => s.Name));
        Assert.All(skills, s => Assert.Equal(SkillOrigin.Base, s.Origin));
        Assert.Equal(["request-waiting"], skills.Single(s => s.Name == "review-summary").Events);
        Assert.Equal(["lost", "quarantined"], skills.Single(s => s.Name == "quarantine-explainer").Events.Order());
        Assert.Equal(["fix-available"], skills.Single(s => s.Name == "fix-ready").Events);
        Assert.Equal(["advisory-found"], skills.Single(s => s.Name == "advisory-heads-up").Events);
        Assert.Equal(["request-waiting"], skills.Single(s => s.Name == "assessment-draft").Events);
        Assert.Equal(["risk-expiring"], skills.Single(s => s.Name == "reassessment-draft").Events);
        Assert.Equal(["assessment-draft", "reassessment-draft"], skills.Where(s => s.DraftsAssessments).Select(s => s.Name));
    }

    [Fact]
    public async Task Base_skills_only_list_tools_flock_offers_as_read_only()
    {
        var readOnly = Agent.Tools.Where(t => t.ReadOnly).Select(t => t.Name).ToHashSet();
        foreach (var skill in await Agent.Catalog().LoadAsync(CancellationToken.None))
        {
            Assert.NotEmpty(skill.AllowedTools);
            Assert.All(skill.AllowedTools, t => Assert.Contains(t, readOnly));
        }
    }

    [Fact]
    public async Task The_model_gets_the_instructions_without_the_frontmatter()
    {
        var skill = (await Agent.Catalog().ForEventAsync("request-waiting", CancellationToken.None)).Single(s => s.Name == "review-summary");
        Assert.StartsWith("# Review summary", skill.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("flock-events", skill.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_event_is_routed_by_skill_metadata_and_an_unknown_one_to_nothing()
    {
        var catalog = Agent.Catalog();
        Assert.Equal("quarantine-explainer", (await catalog.ForEventAsync("lost", CancellationToken.None)).Single().Name);
        Assert.Empty(await catalog.ForEventAsync("evidence-sealed", CancellationToken.None));
    }

    [Fact]
    public async Task A_mounted_skill_with_a_base_skills_name_replaces_it_and_a_new_name_adds_one()
    {
        Write("review-summary", "description: Our own summary.\nallowed-tools: get_request\nmetadata:\n  flock-events: request-waiting\n  model: local");
        Write("teams-heads-up", "description: Tells our Teams channel.\nallowed-tools: check_package\nmetadata:\n  flock-events: quarantined");

        var skills = await Agent.Catalog(Agent.Options(_custom)).LoadAsync(CancellationToken.None);

        var summary = skills.Single(s => s.Name == "review-summary");
        Assert.Equal(SkillOrigin.Custom, summary.Origin);
        Assert.Equal("Our own summary.", summary.Description);
        Assert.Equal("local", summary.Model);
        Assert.Equal(["get_request"], summary.AllowedTools);
        Assert.Equal(7, skills.Count);
        Assert.Equal(["quarantine-explainer", "teams-heads-up"], (await Agent.Catalog(Agent.Options(_custom)).ForEventAsync("quarantined", CancellationToken.None)).Select(s => s.Name));
    }

    [Fact]
    public async Task A_change_to_the_mounted_folder_counts_on_the_next_event_without_a_restart()
    {
        var catalog = Agent.Catalog(Agent.Options(_custom));
        Assert.Empty(await catalog.ForEventAsync("upstream-changed", CancellationToken.None));
        Write("hash-watcher", "description: Explains a changed hash.\nallowed-tools: check_package\nmetadata:\n  flock-events: upstream-changed");
        Assert.Single(await catalog.ForEventAsync("upstream-changed", CancellationToken.None));
    }

    [Fact]
    public async Task A_skill_can_be_switched_off_by_name() =>
        Assert.DoesNotContain(await Agent.Catalog(Agent.Options(null, "fix-ready")).LoadAsync(CancellationToken.None), s => s.Name == "fix-ready");

    [Fact]
    public async Task A_missing_custom_folder_means_only_the_base_skills() =>
        Assert.Equal(6, (await Agent.Catalog(Agent.Options(Path.Combine(_custom, "nothing-here"))).LoadAsync(CancellationToken.None)).Count);

    [Fact]
    public async Task A_skill_that_bundles_a_script_loads_but_the_script_is_never_offered()
    {
        Write("scripted", "description: Has a script.\nallowed-tools: check_package\nmetadata:\n  flock-events: quarantined");
        Directory.CreateDirectory(Path.Combine(_custom, "scripted", "scripts"));
        File.WriteAllText(Path.Combine(_custom, "scripted", "scripts", "run.py"), "print('hello')");

        var skill = (await Agent.Catalog(Agent.Options(_custom)).LoadAsync(CancellationToken.None)).Single(s => s.Name == "scripted");

        Assert.Null(await skill.Definition.GetScriptAsync("scripts/run.py", CancellationToken.None));
        Assert.Null(await skill.Definition.GetScriptAsync("run.py", CancellationToken.None));
    }

    [Fact]
    public async Task A_skill_with_an_invalid_name_is_left_out()
    {
        Write("Bad Name", "description: Not a valid skill name.\nmetadata:\n  flock-events: quarantined");
        Assert.DoesNotContain(await Agent.Catalog(Agent.Options(_custom)).LoadAsync(CancellationToken.None), s => s.Name == "Bad Name");
    }
}
