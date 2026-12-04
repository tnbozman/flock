using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Agent.Mcp;
using Microsoft.Extensions.AI;

namespace Flock.Agent.Evals;

/// <summary>flock as it answered when a case was recorded: its real tool shapes, the case's answers, and notes kept here.</summary>
public sealed class RecordedFlock(IReadOnlyList<RecordedTool> tools, IReadOnlyDictionary<string, JsonNode?> answers) : IFlockConnector, IFlockSession
{
    private readonly List<NoteDraft> notes = [];
    private readonly List<string> calls = [];

    public IReadOnlyList<NoteDraft> Notes => notes;

    public IReadOnlyList<string> Calls => calls;

    public IReadOnlyDictionary<string, AIFunction> ReadTools =>
        tools.Where(t => t.ReadOnly).ToDictionary(t => t.Name, t => (AIFunction)new Tool(t, this), StringComparer.Ordinal);

    public static IReadOnlyList<RecordedTool> LoadTools(string path) =>
        JsonSerializer.Deserialize<List<RecordedTool>>(File.ReadAllText(path), EvalCase.Json) ?? [];

    public Task<IFlockSession> ConnectAsync(CancellationToken cancellationToken) => Task.FromResult<IFlockSession>(this);

    public Task AddNoteAsync(NoteDraft note, CancellationToken cancellationToken)
    {
        notes.Add(note);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private string Answer(string tool)
    {
        calls.Add(tool);
        return answers.TryGetValue(tool, out var answer) && answer is not null
            ? answer is JsonValue value && value.TryGetValue<string>(out var text) ? text : answer.ToJsonString()
            : "flock has nothing on that.";
    }

    private sealed class Tool(RecordedTool tool, RecordedFlock flock) : AIFunction
    {
        public override string Name => tool.Name;

        public override string Description => tool.Description;

        public override JsonElement JsonSchema => tool.InputSchema;

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) =>
            ValueTask.FromResult<object?>(flock.Answer(tool.Name));
    }
}
