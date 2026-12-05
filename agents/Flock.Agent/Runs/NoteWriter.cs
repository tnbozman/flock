using System.Text.RegularExpressions;

namespace Flock.Agent.Runs;

/// <summary>A model's answer, read as a note: plain text and the evidence it cites, or nothing to say.</summary>
public sealed record ReadAnswer(string? Text, IReadOnlyList<string> Evidence)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(Text);
}

/// <summary>
/// Turns a model's answer into a note flock will take (plain text, up to 4,000 characters, up to 10 evidence ids),
/// and adds the agent's own flag when package data tried to talk to it. The flag is the agent's, not the model's,
/// so a model that was steered can't leave it out.
/// </summary>
public static partial class NoteWriter
{
    public const int MaxNoteLength = 4000;
    public const int MaxEvidence = 10;
    public const string NoNote = "NO NOTE";

    public static ReadAnswer Read(string? answer)
    {
        var text = (answer ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (text.Length == 0 || NoNotePattern().IsMatch(text))
        {
            return new ReadAnswer(null, []);
        }

        var evidence = new List<string>();
        var lines = text.Split('\n').ToList();
        var last = lines.FindLastIndex(l => l.TrimStart().StartsWith("Evidence:", StringComparison.OrdinalIgnoreCase));
        if (last >= 0)
        {
            var cited = lines[last].Split(':', 2)[1];
            evidence.AddRange(cited.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(e => e.Trim('`', '.', ' '))
                .Where(e => EvidencePattern().IsMatch(e) && !e.Equals("none", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.Ordinal)
                .Take(MaxEvidence));
            lines.RemoveAt(last);
        }

        var body = string.Join('\n', lines).Trim();
        return new ReadAnswer(body.Length == 0 ? null : body, evidence);
    }

    /// <summary>The note's text: the model's words, then the agent's flag if package data addressed an AI.</summary>
    public static string Compose(string? text, string? suspicious)
    {
        var flag = suspicious is null
            ? null
            : $"Heads-up from the flock agent: text in this package's data addresses an AI assistant (\"{suspicious}\"). " +
              "It was treated as data and changed nothing, but a person should ask why it is there before trusting this package.";
        var room = MaxNoteLength - (flag?.Length + 2 ?? 0);
        var body = text is null ? null : text.Length <= room ? text : text[..(room - 3)] + "...";
        return string.Join("\n\n", new[] { body, flag }.Where(p => !string.IsNullOrEmpty(p)));
    }

    [GeneratedRegex(@"^\W*NO NOTE\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex NoNotePattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:/@+-]{0,99}$")]
    private static partial Regex EvidencePattern();
}
