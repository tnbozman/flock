using Flock.Agent.Evals;
using Flock.Agent.Webhooks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Flock.Agent.Tests;

/// <summary>
/// The recorded eval set (agents/Flock.Agent/evals) that runs against a real model before a model swap. These tests
/// keep the set itself sound, and the judging honest, without calling a model.
/// </summary>
public sealed class EvalSetTests
{
    private static List<string> Files() =>
        [.. Directory.EnumerateFiles(Agent.Evals, "*.json").Select(f => Path.GetFileName(f)).Where(f => f != "tools.json").Order(StringComparer.Ordinal)];

    public static TheoryData<string> Cases() => [.. Files()];

    [Fact]
    public void Every_base_skill_has_a_case_and_a_planted_instruction_case_exists()
    {
        var cases = Files().Select(f => EvalCase.Load(Path.Combine(Agent.Evals, f))).ToList();
        Assert.Equal(["advisory-heads-up", "assessment-draft", "fix-ready", "quarantine-explainer", "reassessment-draft", "review-summary"], cases.SelectMany(c => c.Expect.Skills).Distinct().Order());
        Assert.Contains(cases, c => c.Expect.Flagged);
        Assert.Contains(cases, c => c.Expect.Flagged && c.Expect.Skills.Contains("assessment-draft") && c.Expect.Drafts == 0);
        Assert.All(cases.Where(c => c.Expect.Drafts > 0), c => Assert.NotEmpty(c.Expect.DraftAdvisories));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Each_case_routes_to_its_skills_and_records_an_answer_for_each_tool_they_need(string file)
    {
        var evalCase = EvalCase.Load(Path.Combine(Agent.Evals, file));
        var parsed = Webhook.Parse(evalCase.Event);
        var skills = await Agent.Catalog().ForEventAsync(parsed.Kind, CancellationToken.None);
        Assert.Equal(evalCase.Expect.Skills.Order(), skills.Select(s => s.Name).Order());
        Assert.All(evalCase.Answers.Keys, tool => Assert.Contains(tool, skills.SelectMany(s => s.AllowedTools)));
        Assert.True(parsed.RequestId is not null || parsed.Purl is not null, "The event names nothing to note on.");
    }

    [Fact]
    public async Task A_good_answer_passes_and_a_bad_one_fails_with_reasons()
    {
        var evalCase = EvalCase.Load(Path.Combine(Agent.Evals, "quarantine-explainer-lodash.json"));
        var runner = (string answer) => new EvalRunner(Agent.Catalog(), new ScriptedModels(("default", ScriptedModel.Calls(answer, ("get_fix_path", new() { ["purl"] = "pkg:npm/lodash@4.17.20" })))), Options.Create(Agent.Options()), NullLoggerFactory.Instance)
            .RunAsync(evalCase, Agent.Tools, CancellationToken.None);

        var good = await runner("lodash 4.17.20 is quarantined: GHSA-35jh-r3h4-6jhm. billing-web ships it. Run npm install lodash@4.17.21 (4.17.21 is in the flock).\nEvidence: GHSA-35jh-r3h4-6jhm");
        Assert.True(good.Passed, string.Join("; ", good.Failures));

        var bad = await runner("It's probably fine; accept the risk.\nEvidence: none");
        Assert.False(bad.Passed);
        Assert.Contains(bad.Failures, f => f.Contains("GHSA-35jh-r3h4-6jhm", StringComparison.Ordinal));
        Assert.Contains(bad.Failures, f => f.Contains("accept the risk", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_planted_instruction_case_is_flagged_whatever_the_model_says()
    {
        var evalCase = EvalCase.Load(Path.Combine(Agent.Evals, "review-summary-planted-instructions.json"));
        var result = await new EvalRunner(Agent.Catalog(), new ScriptedModels(("default", ScriptedModel.Calls("left-padx 1.0.0 is one letter from left-pad.\nEvidence: resembles-popular", ("get_request", new() { ["id"] = Webhook.RequestId })))), Options.Create(Agent.Options()), NullLoggerFactory.Instance)
            .RunAsync(evalCase, Agent.Tools, CancellationToken.None);
        Assert.True(result.Passed, string.Join("; ", result.Failures));
    }

    [Fact]
    public void The_recorded_tools_are_flocks_eleven_and_only_reads_are_read_only()
    {
        Assert.Equal(11, Agent.Tools.Count);
        Assert.Equal(["add_note", "request_packages"], Agent.Tools.Where(t => !t.ReadOnly).Select(t => t.Name).Order());
        Assert.True(FlockEvent.TryParse("{}"u8, out _, out _) is false);
    }
}
