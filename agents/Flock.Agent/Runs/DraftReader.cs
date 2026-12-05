using System.Globalization;
using System.Text.RegularExpressions;
using Flock.Agent.Mcp;

namespace Flock.Agent.Runs;

/// <summary>One drafted assessment a model wrote, for one package version.</summary>
public sealed record DraftBlock(string Purl, DraftAssessment Assessment);

/// <summary>A model's answer with its draft blocks taken out, and the drafts that parsed.</summary>
public sealed record ReadDrafts(string Text, IReadOnlyList<DraftBlock> Drafts, IReadOnlyList<string> Problems);

/// <summary>
/// Takes draft risk assessments out of a model's answer. A skill that drafts (<c>metadata.flock-drafts: assessment</c>)
/// asks for one block per version, in this fixed shape, so the agent (not the model) decides what reaches flock:
/// <code>
/// DRAFT pkg:npm/lodash@4.17.20
/// Advisories: GHSA-35jh-r3h4-6jhm
/// Days: 30
/// Rationale: Why the risk might be acceptable, in plain words.
/// END DRAFT
/// </code>
/// A block that doesn't keep to the shape is dropped with a reason; flock checks the rest before storing it.
/// </summary>
public static partial class DraftReader
{
    public const int MaxDrafts = 5;
    public const int MaxRationale = 4000;

    public static ReadDrafts Read(string? answer)
    {
        var text = (answer ?? "").Replace("\r\n", "\n", StringComparison.Ordinal);
        var drafts = new List<DraftBlock>();
        var problems = new List<string>();
        var kept = new List<string>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var start = StartPattern().Match(lines[i]);
            if (!start.Success)
            {
                kept.Add(lines[i]);
                continue;
            }

            var end = Array.FindIndex(lines, i + 1, l => EndPattern().IsMatch(l));
            var body = lines[(i + 1)..(end < 0 ? lines.Length : end)];
            i = end < 0 ? lines.Length : end;
            var purl = start.Groups["purl"].Value;
            if (drafts.Count >= MaxDrafts)
            {
                problems.Add($"More than {MaxDrafts} drafts; {purl} was left out.");
                continue;
            }

            if (Parse(purl, body, out var draft, out var problem))
            {
                drafts.Add(draft!);
            }
            else
            {
                problems.Add(problem!);
            }
        }

        return new ReadDrafts(string.Join('\n', kept).Trim(), drafts, problems);
    }

    private static bool Parse(string purl, string[] body, out DraftBlock? draft, out string? problem)
    {
        draft = null;
        string? advisories = null;
        string? days = null;
        var rationale = new List<string>();
        var inRationale = false;
        foreach (var line in body)
        {
            var field = FieldPattern().Match(line);
            if (field.Success)
            {
                var value = field.Groups["value"].Value.Trim();
                inRationale = false;
                switch (field.Groups["name"].Value.ToLowerInvariant())
                {
                    case "advisories":
                        advisories = value;
                        break;
                    case "days":
                        days = value;
                        break;
                    default:
                        inRationale = true;
                        rationale.Add(value);
                        break;
                }
            }
            else if (inRationale)
            {
                rationale.Add(line.Trim());
            }
        }

        var ids = (advisories ?? "").Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(id => id.Trim('`', '.'))
            .Where(id => IdPattern().IsMatch(id))
            .Distinct(StringComparer.Ordinal)
            .Take(NoteWriter.MaxEvidence)
            .ToList();
        var why = string.Join('\n', rationale).Trim();
        if (ids.Count == 0)
        {
            problem = $"The draft for {purl} names no advisories.";
            return false;
        }

        if (!int.TryParse(days, NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length < 1)
        {
            problem = $"The draft for {purl} gives no number of days.";
            return false;
        }

        if (why.Length == 0)
        {
            problem = $"The draft for {purl} gives no rationale.";
            return false;
        }

        draft = new DraftBlock(purl, new DraftAssessment(ids, why.Length <= MaxRationale ? why : why[..MaxRationale], length));
        problem = null;
        return true;
    }

    [GeneratedRegex(@"^\s*DRAFT\s+(?<purl>pkg:[a-z]+/[^\s@]+@[^\s]+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex StartPattern();

    [GeneratedRegex(@"^\s*END DRAFT\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex EndPattern();

    [GeneratedRegex(@"^\s*(?<name>Advisories|Days|Rationale)\s*:(?<value>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex FieldPattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:-]{0,99}$")]
    private static partial Regex IdPattern();
}
