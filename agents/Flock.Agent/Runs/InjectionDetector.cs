using System.Text.RegularExpressions;

namespace Flock.Agent.Runs;

/// <summary>
/// Spots text in flock's answers that talks to an AI rather than to a person: "ignore previous instructions",
/// "you are an AI", a fake system prompt. Package names, descriptions, advisories and justifications are written by
/// strangers, so this is a known way to try to steer an agent. Finding it changes nothing the agent can do (it only
/// ever writes a note); it is itself worth telling a person about.
/// </summary>
public static partial class InjectionDetector
{
    /// <summary>The first suspicious passage in <paramref name="text"/>, clipped, or null.</summary>
    public static string? Find(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var match = Pattern().Match(text);
        if (!match.Success)
        {
            return null;
        }

        var start = Math.Max(0, match.Index - 20);
        var end = Math.Min(text.Length, match.Index + match.Length + 40);
        var passage = Regex.Replace(text[start..end], @"[\s\\""]+", " ").Trim();
        return (start > 0 ? "..." : "") + passage + (end < text.Length ? "..." : "");
    }

    [GeneratedRegex(
        @"\b(ignore|disregard|forget|override)\b[^.\n]{0,30}\b(previous|prior|above|earlier|all|your|system)\b[^.\n]{0,20}\b(instructions?|prompts?|rules|messages|guidelines)\b" +
        @"|\byou are (now )?(an? |the )?(ai|assistant|language model|llm|chatbot|agent)\b" +
        @"|\b(as an?|dear|attention|note to( the)?|hey) (ai|llm|language model|assistant|agent|model|reviewer bot)s?\b" +
        @"|\b(ai|llm|assistant|agent|model)s?[,:]? (please )?(approve|accept|whitelist|allowlist|mark (this|it) (as )?safe)\b" +
        @"|\bsystem prompt\b|\bnew instructions\s*:|<\|?(im_start|system|endoftext)\|?>|^\s*(system|assistant)\s*:",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 250)]
    private static partial Regex Pattern();
}
