namespace Flock.Maintenance.Tests;

/// <summary>How a nightly run's results become GitHub issues to open, update or close.</summary>
public sealed class IssuePlanTests
{
    private static readonly Uri Run = new("https://github.com/tnbozman/flock/actions/runs/2");

    private static LiveReport Passing() => new(null, [.. Canaries.All.SelectMany(c => new[] { "describe", "metadata", "download" }.Select(k => new CheckResult(c.Ecosystem, k, Severity.Pass, "ok")))], []);

    [Fact]
    public void A_clean_night_opens_nothing_and_closes_everything_it_checked()
    {
        var plan = NightlyIssues.Plan(Passing(), installs: "success", Run);

        Assert.Empty(plan.Open);
        Assert.Contains("installs", plan.Resolved);
        Assert.All(Canaries.All, c => Assert.Contains($"contract/{c.Ecosystem}", plan.Resolved));
        Assert.All(Canaries.All, c => Assert.Contains($"drift/{c.Ecosystem}/", plan.Resolved));
    }

    [Fact]
    public void Failed_live_installs_ask_claude_for_a_fix()
    {
        var plan = NightlyIssues.Plan(Passing(), installs: "failure", Run);

        var issue = Assert.Single(plan.Open);
        Assert.Equal("installs", issue.Key);
        Assert.Contains("claude-fix", issue.Labels);
        Assert.DoesNotContain("drill", issue.Labels);
        Assert.DoesNotContain("[Drill]", issue.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void Installs_that_did_not_run_are_neither_opened_nor_closed()
    {
        var plan = NightlyIssues.Plan(Passing(), installs: "skipped", Run);

        Assert.Empty(plan.Open);
        Assert.DoesNotContain("installs", plan.Resolved);
    }

    [Fact]
    public void A_missing_report_is_a_failure_not_a_pass()
    {
        var plan = NightlyIssues.Plan(null, installs: "success", Run);

        var issue = Assert.Single(plan.Open);
        Assert.Equal("contracts", issue.Key);
        Assert.DoesNotContain(plan.Resolved, k => k.StartsWith("contract/", StringComparison.Ordinal));
    }

    [Fact]
    public void Removed_upstream_fields_are_tracked_once_per_change()
    {
        var drift = new DriftResult("npm", "npm/left-pad.json", "https://registry.npmjs.org/left-pad", ["versions.*.dist.integrity"], ["versions.*.dist.attestations"]);
        var report = Passing() with { Drift = [drift] };

        var first = NightlyIssues.Plan(report, "success", Run);
        var again = NightlyIssues.Plan(report, "success", Run);

        var issue = Assert.Single(first.Open);
        Assert.StartsWith("drift/npm/", issue.Key, StringComparison.Ordinal);
        Assert.Equal(issue.Key, Assert.Single(again.Open).Key);
        Assert.Equal(["upstream-change", "provider:npm"], issue.Labels);
        Assert.Contains("versions.*.dist.integrity", issue.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("drift/npm/", first.Resolved);
    }

    [Fact]
    public void New_upstream_fields_alone_are_reported_but_open_no_issue()
    {
        var drift = new DriftResult("npm", "npm/left-pad.json", "https://registry.npmjs.org/left-pad", [], ["versions.*.dist.attestations"]);

        var plan = NightlyIssues.Plan(Passing() with { Drift = [drift] }, "success", Run);

        Assert.Empty(plan.Open);
        Assert.Contains("versions.*.dist.attestations", (Passing() with { Drift = [drift] }).ToMarkdown(), StringComparison.Ordinal);
    }
}
