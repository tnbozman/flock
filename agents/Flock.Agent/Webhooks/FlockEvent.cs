using System.Text.Json;
using System.Text.RegularExpressions;

namespace Flock.Agent.Webhooks;

/// <summary>
/// One of flock's notifications, as its CloudEvents webhook delivers it (<c>flock.notifications.&lt;kind&gt;.v1</c>).
/// Events are thin: a kind, a subject naming what it's about, a title and a link. The agent reads the details
/// over MCP. Title and body can carry package names, which strangers choose, so they are data, never instructions.
/// </summary>
public sealed partial record FlockEvent(string Id, string Kind, string Subject, string? Title, string? Body, string? Link, DateTimeOffset? Time)
{
    private const string TypePrefix = "flock.notifications.";
    private const string TypeSuffix = ".v1";

    /// <summary>The request it's about: request kinds name the request's id as their subject.</summary>
    public Guid? RequestId =>
        Kind.StartsWith("request-", StringComparison.Ordinal) && Guid.TryParse(Subject, out var id) ? id : null;

    /// <summary>
    /// What happened, once: the event id, except for <c>request-waiting</c>, which flock raises twice for a red request
    /// (once for team leads, once for cyber leads). One look at a request is enough, so both count as one occurrence:
    /// the queue runs it once and the note's idempotency key is the same.
    /// </summary>
    public string Occurrence => Kind == "request-waiting" && RequestId is { } id ? $"{Kind}:{id}" : Id;

    /// <summary>The package version it's about: the first package URL in the subject.</summary>
    public string? Purl => Purls.ElementAtOrDefault(0);

    /// <summary>A second package URL, such as the release that fixes it (<c>fix-available</c>).</summary>
    public string? RelatedPurl => Purls.ElementAtOrDefault(1);

    /// <summary>The advisory it's about (<c>advisory-found</c>): the subject's word after the package URL.</summary>
    public string? AdvisoryId =>
        Kind == "advisory-found" ? Words.Skip(1).FirstOrDefault(w => !w.StartsWith("pkg:", StringComparison.Ordinal)) : null;

    private string[] Words => Subject.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private IEnumerable<string> Purls => Words.Where(w => w.StartsWith("pkg:", StringComparison.Ordinal));

    /// <summary>Reads a structured-mode CloudEvent from flock. Anything else is refused with a reason.</summary>
    public static bool TryParse(ReadOnlySpan<byte> body, out FlockEvent? flockEvent, out string? error)
    {
        flockEvent = null;
        try
        {
            using var document = JsonDocument.Parse(body.ToArray());
            var root = document.RootElement;
            var type = Text(root, "type");
            var id = Text(root, "id");
            if (root.ValueKind != JsonValueKind.Object || Text(root, "specversion") != "1.0" || id is null || type is null)
            {
                error = "Not a CloudEvents 1.0 structured event.";
                return false;
            }

            if (!type.StartsWith(TypePrefix, StringComparison.Ordinal) || !type.EndsWith(TypeSuffix, StringComparison.Ordinal))
            {
                error = $"Not a flock notification: {Clip(type)}.";
                return false;
            }

            var kind = type[TypePrefix.Length..^TypeSuffix.Length];
            if (!KindPattern().IsMatch(kind) || id.Length > 64)
            {
                error = "The event's kind or id isn't one flock sends.";
                return false;
            }

            var data = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : default;
            DateTimeOffset? time = DateTimeOffset.TryParse(Text(root, "time"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : null;
            flockEvent = new FlockEvent(id, kind, Clip(Text(root, "subject") ?? "", 640), Clip(Text(data, "title")), Clip(Text(data, "body"), 2000), Clip(Text(data, "link")), time);
            error = null;
            return true;
        }
        catch (JsonException)
        {
            error = "The body isn't JSON.";
            return false;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(text))]
    private static string? Clip(string? text, int length = 400) => text is null || text.Length <= length ? text : text[..length];

    [GeneratedRegex("^[a-z][a-z-]{0,39}$")]
    private static partial Regex KindPattern();
}
