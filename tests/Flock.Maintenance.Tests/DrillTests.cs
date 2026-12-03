namespace Flock.Maintenance.Tests;

/// <summary>
/// Sprint 11's demo, kept as a regression test: a simulated upstream break (PyPI stops answering its
/// JSON simple API) fails only that provider's contract, as a break rather than a pass, and becomes one
/// nightly issue that asks Claude for a fix PR. A hash that changes for a published version is the
/// opposite case: it goes to people, never to an automatic fix.
/// </summary>
public sealed class DrillTests
{
    private static readonly Uri Run = new("https://github.com/tnbozman/flock/actions/runs/1");

    private static Task<IReadOnlyList<CheckResult>> Checks(string drill) =>
        new UpstreamChecks(Recorded.For).RunAsync(Canaries.All, Drills.Find(drill), CancellationToken.None);

    [Fact]
    public async Task A_simulated_pypi_break_fails_only_the_pypi_contract()
    {
        var results = await Checks("pypi-simple-html-only");

        Assert.Contains(results, r => r is { Ecosystem: "pypi", Severity: Severity.Break });
        Assert.All(results.Where(r => r.Ecosystem != "pypi"), r => Assert.Equal(Severity.Pass, r.Severity));
        Assert.DoesNotContain(results, r => r.Severity == Severity.Security);
    }

    [Fact]
    public async Task The_break_becomes_one_issue_that_asks_claude_for_a_fix()
    {
        var report = new LiveReport("pypi-simple-html-only", await Checks("pypi-simple-html-only"), []);

        var plan = NightlyIssues.Plan(report, installs: "skipped", Run);

        var issue = Assert.Single(plan.Open);
        Assert.Equal("contract/pypi", issue.Key);
        Assert.StartsWith("[Drill] ", issue.Title, StringComparison.Ordinal);
        Assert.Contains("pypi", issue.Title, StringComparison.Ordinal);
        Assert.Equal(["nightly-failure", "provider:pypi", "claude-fix", "drill"], issue.Labels);
        Assert.Contains("<!-- flock-maintenance:contract/pypi -->", issue.Body, StringComparison.Ordinal);
        Assert.Contains("--ecosystem pypi --drill pypi-simple-html-only", issue.Body, StringComparison.Ordinal);
        Assert.Contains(Run.ToString(), issue.Body, StringComparison.Ordinal);
        Assert.Contains("contract/npm", plan.Resolved);
        Assert.DoesNotContain("contract/pypi", plan.Resolved);
    }

    [Fact]
    public async Task Every_registry_down_is_a_break_never_a_pass()
    {
        var results = await Checks("upstream-down");

        Assert.All(Canaries.All, c => Assert.Contains(results, r => r.Ecosystem == c.Ecosystem && r.Severity == Severity.Break));
        Assert.DoesNotContain(results, r => r.Severity == Severity.Pass);
    }

    [Fact]
    public async Task A_changed_hash_for_a_published_version_goes_to_people_not_to_claude()
    {
        var report = new LiveReport("npm-hash-swapped", await Checks("npm-hash-swapped"), []);

        Assert.Contains(report.Checks, r => r is { Ecosystem: "npm", Severity: Severity.Security });
        var issue = Assert.Single(NightlyIssues.Plan(report, installs: "skipped", Run).Open);
        Assert.Contains("security-review", issue.Labels);
        Assert.DoesNotContain("claude-fix", issue.Labels);
    }

    [Fact]
    public void An_unknown_drill_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Drills.Find("nope"));
    }
}
