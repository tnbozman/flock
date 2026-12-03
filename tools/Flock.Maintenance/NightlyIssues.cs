using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Flock.Maintenance;

/// <summary>An issue the nightly run keeps open, found again by its <see cref="Key"/>.</summary>
public sealed record IssueDraft(string Key, string Title, string Body, IReadOnlyList<string> Labels);

/// <param name="Open">Issues to open, or to comment on when one with the same key is already open.</param>
/// <param name="Resolved">Keys (or key prefixes, ending in <c>/</c>) whose open issues this run proves fixed.</param>
public sealed record IssuePlan(IReadOnlyList<IssueDraft> Open, IReadOnlyList<string> Resolved);

/// <summary>
/// Turns a nightly run into GitHub issues. A provider that breaks gets one issue labelled for Claude to fix;
/// a hash that changes for a published version gets one labelled for people, because that is what an attack
/// looks like and no agent should "fix" it. Drift that removes fields is tracked for the weekly upstream watch.
/// </summary>
public static class NightlyIssues
{
    public const string Marker = "flock-maintenance";

    /// <param name="live">The contract report, or null when the contracts job produced none.</param>
    /// <param name="installs">The live-installs job's result: success, failure, cancelled or skipped.</param>
    /// <param name="run">The workflow run, for links.</param>
    public static IssuePlan Plan(LiveReport? live, string installs, Uri run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var open = new List<IssueDraft>();
        var resolved = new List<string>();
        var drill = live?.Drill;

        if (live is null)
        {
            open.Add(Draft("contracts", "Nightly: the live provider contracts produced no report", drill,
                ["nightly-failure", "claude-fix"],
                $"The contracts job ended without a report, so no provider was proven to work. See the [run]({run}).", run, reproduce: null));
        }
        else
        {
            foreach (var group in live.Checks.GroupBy(c => c.Ecosystem, StringComparer.Ordinal))
            {
                var ecosystem = group.Key;
                var key = $"contract/{ecosystem}";
                var failed = group.Where(c => c.Severity != Severity.Pass).ToList();
                if (failed.Count == 0)
                {
                    resolved.Add(key);
                    continue;
                }

                var reproduce = $"dotnet run --project tools/Flock.Maintenance -- live --ecosystem {ecosystem}" + (drill is null ? string.Empty : $" --drill {drill}");
                var body = new StringBuilder();
                if (failed.Any(c => c.Severity == Severity.Security))
                {
                    body.AppendLine("**Upstream now serves something different for a version that was already published.** That is what a compromised registry or maintainer account looks like. A person must look before anything changes: don't update fixtures or pinned hashes to make this pass.");
                    body.AppendLine();
                    open.Add(Draft(key, $"Nightly: {ecosystem} upstream changed a published version's hash", drill,
                        ["nightly-failure", $"provider:{ecosystem}", "security-review"], body + Table(group), run, reproduce));
                }
                else
                {
                    body.AppendLine(CultureInfo.InvariantCulture, $"The `{ecosystem}` provider no longer works with what its live registry answers. Find out what upstream changed, and change the provider so it works again without ever serving anything unverified. Record the new upstream answer as a fixture and add a failing test first (CLAUDE.md, \"Adding a package ecosystem\").");
                    body.AppendLine();
                    open.Add(Draft(key, $"Nightly: {ecosystem} provider fails against the live registry", drill,
                        ["nightly-failure", $"provider:{ecosystem}", "claude-fix"], body + Table(group), run, reproduce));
                }
            }

            foreach (var ecosystem in Canaries.All.Select(c => c.Ecosystem))
            {
                var drifts = live.Drift.Where(d => d.Ecosystem == ecosystem && d.Error is null).ToList();
                var removed = drifts.Where(d => d.Removed.Count > 0).ToList();
                if (removed.Count == 0)
                {
                    if (live.Drift.All(d => d.Ecosystem != ecosystem || d.Error is null))
                    {
                        resolved.Add($"drift/{ecosystem}/");
                    }

                    continue;
                }

                var fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', removed.SelectMany(d => d.Removed.Select(p => $"{d.Fixture} {p}"))))))[..12];
                var body = new StringBuilder();
                body.AppendLine(CultureInfo.InvariantCulture, $"The live `{ecosystem}` registry no longer answers with fields that flock's recorded fixtures have. The contract checks still decide whether the provider works; this tracks the change so the provider and fixtures can follow it before it matters.");
                body.AppendLine();
                foreach (var d in removed)
                {
                    body.AppendLine(CultureInfo.InvariantCulture, $"- [{d.Fixture}]({d.Url}):");
                    foreach (var path in d.Removed)
                    {
                        body.AppendLine(CultureInfo.InvariantCulture, $"  - removed `{path}`");
                    }
                }

                open.Add(Draft($"drift/{ecosystem}/{fingerprint}", $"Upstream change: the {ecosystem} registry dropped fields flock recorded", drill,
                    ["upstream-change", $"provider:{ecosystem}"], body.ToString(), run, reproduce: "dotnet run --project tools/Flock.Maintenance -- live"));
            }
        }

        switch (installs)
        {
            case "success":
                resolved.Add("installs");
                break;
            case "failure":
                open.Add(Draft("installs", "Nightly: live installs through the gate failed", drill, ["nightly-failure", "claude-fix"],
                    "Real package managers (npm, pip, dotnet, docker, mvn and gradle, each at its latest release) failed to install through flock against the live registries. The failing step of the `installs` job names the client; its script is under `deploy/e2e/`. A new client release may have changed how it talks to registries.",
                    run, reproduce: "docker compose up -d --build && deploy/e2e/<client>.sh   (docs/e2e.md)"));
                break;
        }

        return new IssuePlan(open, resolved);
    }

    private static IssueDraft Draft(string key, string title, string? drill, string[] labels, string body, Uri run, string? reproduce)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"<!-- {Marker}:{key} -->");
        if (drill is not null)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"> **Drill.** This break was simulated (`{drill}`) to rehearse the maintenance loop; the live registry is fine. A fix should still make flock handle this change if it ever happens for real. Mark the PR as a drill.");
            text.AppendLine();
        }

        text.AppendLine(body.TrimEnd());
        text.AppendLine();
        if (reproduce is not null)
        {
            text.AppendLine("Reproduce:");
            text.AppendLine();
            text.AppendLine("```sh");
            text.AppendLine(reproduce);
            text.AppendLine("```");
            text.AppendLine();
        }

        text.AppendLine(CultureInfo.InvariantCulture, $"Seen in [this nightly run]({run}). See `docs/maintenance.md`.");
        return new(key, (drill is null ? string.Empty : "[Drill] ") + title, text.ToString(), drill is null ? labels : [.. labels, "drill"]);
    }

    private static string Table(IEnumerable<CheckResult> checks)
    {
        var md = new StringBuilder();
        md.AppendLine("| Check | Result | Detail |");
        md.AppendLine("| --- | --- | --- |");
        foreach (var c in checks)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"| {c.Check} | {LiveReport.Icon(c.Severity)} | {LiveReport.Cell(c.Detail)} |");
        }

        return md.ToString();
    }
}
