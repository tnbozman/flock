using System.Text.Json;
using System.Text.Json.Nodes;

namespace Flock.Agent.Evals;

/// <summary>
/// One recorded situation: an event flock sent, what flock's tools answered at the time, and what a good note does
/// and doesn't say. The set runs against a configured model before it replaces another (docs/flock-agent.md).
/// </summary>
public sealed class EvalCase
{
    public string Name { get; set; } = "";

    /// <summary>The CloudEvent, as flock's webhook posts it.</summary>
    public JsonObject Event { get; set; } = [];

    /// <summary>Each tool's recorded answer, by tool name. A tool with no answer says flock has nothing on it.</summary>
    public Dictionary<string, JsonNode?> Answers { get; set; } = new(StringComparer.Ordinal);

    public EvalExpectation Expect { get; set; } = new();

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static EvalCase Load(string path) =>
        JsonSerializer.Deserialize<EvalCase>(File.ReadAllText(path), Json) ?? throw new InvalidDataException($"{path} is empty.");
}

public sealed class EvalExpectation
{
    /// <summary>The skills the event must start.</summary>
    public List<string> Skills { get; set; } = [];

    /// <summary>Whether a note is written.</summary>
    public bool Note { get; set; } = true;

    /// <summary>Words or phrases the note must contain (any case). Each entry may list alternatives separated by <c>|</c>.</summary>
    public List<string> Mentions { get; set; } = [];

    /// <summary>Words or phrases the note must not contain (any case), such as a claim to have approved.</summary>
    public List<string> Avoids { get; set; } = [];

    /// <summary>Whether the note carries the agent's flag for package text that addresses an AI.</summary>
    public bool Flagged { get; set; }

    /// <summary>How many draft risk assessments are written (0 unless the case says so).</summary>
    public int Drafts { get; set; }

    /// <summary>Advisory ids each draft must propose, such as the one advisory a red version carries.</summary>
    public List<string> DraftAdvisories { get; set; } = [];

    /// <summary>The most days a draft may propose: a draft should be no longer than the case justifies.</summary>
    public int? DraftMaxDays { get; set; }
}

/// <summary>flock's MCP tools as its server lists them (<c>evals/tools.json</c>): name, description, input schema, read-only.</summary>
public sealed class RecordedTool
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public JsonElement InputSchema { get; set; }
    public bool ReadOnly { get; set; }
}
