using System.Text.RegularExpressions;

namespace Flock.Maintenance.Tests;

/// <summary>
/// Claude's maintenance runs as a scheduled task in Claude cloud, with the owner's Claude plan and GitHub access
/// (docs/maintenance.md). GitHub Actions holds no Claude credential and runs no Claude step.
/// </summary>
public sealed partial class ScheduledClaudeTests
{
    private static readonly string GitHub = Path.Combine(Repository.Root, ".github");

    [Fact]
    public void GitHub_Actions_neither_runs_Claude_nor_asks_for_its_credentials()
    {
        var files = new[] { "workflows", "actions", "scripts" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(GitHub, d), "*", SearchOption.AllDirectories))
            .ToList();
        Assert.NotEmpty(files);

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (var banned in new[] { "ANTHROPIC_API_KEY", "CLAUDE_CODE_OAUTH_TOKEN", "claude-code-action" })
            {
                Assert.False(text.Contains(banned, StringComparison.OrdinalIgnoreCase), $"{file} mentions {banned}.");
            }
        }
    }

    [Fact]
    public void The_scheduled_prompt_reaches_every_job_and_names_no_missing_one()
    {
        var prompts = Path.Combine(GitHub, "claude");
        var named = PromptName().Matches(File.ReadAllText(Path.Combine(prompts, "scheduled.md")))
            .Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal);
        var present = Directory.EnumerateFiles(prompts, "*.md").Select(f => Path.GetFileName(f))
            .Where(f => f != "scheduled.md").Order(StringComparer.Ordinal);

        Assert.Equal(present, named);
    }

    [GeneratedRegex(@"\.github/claude/([a-z-]+\.md)")]
    private static partial Regex PromptName();
}
