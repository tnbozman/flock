using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Flock.Maintenance;

/// <summary>How a check came out. Anything but <see cref="Pass"/> fails the run.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Severity>))]
public enum Severity
{
    Pass,

    /// <summary>The provider no longer works with what upstream answers: a protocol or API change, or an outage.</summary>
    Break,

    /// <summary>Upstream now serves different bytes or a different hash for a published version. People look first.</summary>
    Security,
}

/// <param name="Ecosystem">The provider checked.</param>
/// <param name="Check"><c>describe</c>, <c>metadata</c> or <c>download</c>.</param>
/// <param name="Severity">How it came out.</param>
/// <param name="Detail">What was seen, in a sentence.</param>
public sealed record CheckResult(string Ecosystem, string Check, Severity Severity, string Detail);

/// <summary>Fields a registry no longer answers with (<see cref="Removed"/>) or has started to (<see cref="Added"/>), against a recorded fixture.</summary>
public sealed record DriftResult(string Ecosystem, string Fixture, string Url, IReadOnlyList<string> Removed, IReadOnlyList<string> Added)
{
    /// <summary>Why the comparison couldn't be made, such as the registry being down. The contract checks report outages.</summary>
    public string? Error { get; init; }
}

/// <summary>One live run: every contract check, and the drift of every recorded fixture.</summary>
public sealed record LiveReport(string? Drill, IReadOnlyList<CheckResult> Checks, IReadOnlyList<DriftResult> Drift)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    [JsonIgnore]
    public bool Passed => Checks.All(c => c.Severity == Severity.Pass);

    public string ToMarkdown()
    {
        var md = new StringBuilder();
        md.AppendLine(Drill is null ? "## Live provider contracts" : $"## Live provider contracts (drill: `{Drill}`)");
        md.AppendLine();
        md.AppendLine("| Ecosystem | Check | Result | Detail |");
        md.AppendLine("| --- | --- | --- | --- |");
        foreach (var c in Checks)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"| `{c.Ecosystem}` | {c.Check} | {Icon(c.Severity)} | {Cell(c.Detail)} |");
        }

        if (Drift.Count > 0)
        {
            md.AppendLine();
            md.AppendLine("## Upstream drift against recorded fixtures");
            md.AppendLine();
            foreach (var d in Drift)
            {
                var what = d.Error is not null ? $"not compared: {d.Error}"
                    : d.Removed.Count == 0 && d.Added.Count == 0 ? "no change"
                    : $"{d.Removed.Count} removed, {d.Added.Count} new";
                md.AppendLine(CultureInfo.InvariantCulture, $"- `{d.Ecosystem}` [{d.Fixture}]({d.Url}): {what}");
                foreach (var path in d.Removed)
                {
                    md.AppendLine(CultureInfo.InvariantCulture, $"  - removed `{path}`");
                }

                foreach (var path in d.Added.Take(10))
                {
                    md.AppendLine(CultureInfo.InvariantCulture, $"  - new `{path}`");
                }

                if (d.Added.Count > 10)
                {
                    md.AppendLine(CultureInfo.InvariantCulture, $"  - and {d.Added.Count - 10} more new fields (recorded fixtures may be trimmed; only removals open an issue)");
                }
            }
        }

        return md.ToString();
    }

    internal static string Icon(Severity severity) => severity switch
    {
        Severity.Pass => "pass",
        Severity.Break => "**break**",
        _ => "**security**",
    };

    internal static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).ReplaceLineEndings(" ");
}
