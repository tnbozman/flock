using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;

namespace Flock.Agent.Mcp;

/// <summary>What a note is about: a request, or a package version.</summary>
public sealed record NoteTarget(Guid? RequestId, string? Purl)
{
    public override string ToString() => RequestId?.ToString() ?? Purl ?? "nothing";
}

/// <summary>
/// A risk assessment drafted for a cyber lead: the advisories it proposes to accept, why, and for how long. flock
/// checks it can be recorded; only a cyber lead ever records it.
/// </summary>
public sealed record DraftAssessment(IReadOnlyList<string> AdvisoryIds, string Rationale, int Days);

/// <summary>The note a skill run leaves for the people who decide, and the draft assessment it carries, if any.</summary>
public sealed record NoteDraft(NoteTarget Target, string Text, IReadOnlyList<string> Evidence, string IdempotencyKey, DraftAssessment? Assessment = null);

/// <summary>One run's session with flock.</summary>
public interface IFlockSession : IAsyncDisposable
{
    /// <summary>flock's read-only tools, by name: the only tools a model is ever given.</summary>
    IReadOnlyDictionary<string, AIFunction> ReadTools { get; }

    /// <summary>Adds the note. The agent writes it, not the model, so a model can't put a note anywhere else.</summary>
    Task AddNoteAsync(NoteDraft note, CancellationToken cancellationToken);
}

/// <summary>Opens a session with flock.</summary>
public interface IFlockConnector
{
    Task<IFlockSession> ConnectAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Talks to flock's MCP server over streamable HTTP with the agent token. flock serves MCP statelessly, so each run
/// opens its own session and the agent holds nothing between runs.
/// </summary>
public sealed class McpFlockConnector(IOptions<AgentOptions> options, IHttpClientFactory http, ILoggerFactory loggers) : IFlockConnector
{
    public const string HttpClientName = "flock";
    public const string AddNoteTool = "add_note";

    public async Task<IFlockSession> ConnectAsync(CancellationToken cancellationToken)
    {
        var flock = options.Value.Flock;
        var token = await ReadTokenAsync(flock, cancellationToken);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = flock.McpUrl ?? throw new InvalidOperationException("Agent:Flock:McpUrl isn't set."),
                TransportMode = HttpTransportMode.StreamableHttp,
                Name = "flock",
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" },
            },
            http.CreateClient(HttpClientName),
            loggers,
            ownsHttpClient: true);
        var client = await McpClient.CreateAsync(
            transport,
            new McpClientOptions { ClientInfo = new() { Name = "flock-agent", Version = typeof(McpFlockConnector).Assembly.GetName().Version?.ToString() ?? "0.0.0" } },
            loggers,
            cancellationToken);
        try
        {
            var tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
            var readOnly = tools
                .Where(t => t.ProtocolTool.Annotations?.ReadOnlyHint == true)
                .ToDictionary(t => t.Name, t => (AIFunction)t, StringComparer.Ordinal);
            return new Session(client, readOnly);
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
    }

    internal static async Task<string> ReadTokenAsync(FlockConnectionOptions flock, CancellationToken cancellationToken)
    {
        var token = !string.IsNullOrWhiteSpace(flock.TokenFile)
            ? await File.ReadAllTextAsync(flock.TokenFile, cancellationToken)
            : flock.Token;
        return string.IsNullOrWhiteSpace(token)
            ? throw new InvalidOperationException("The agent has no flock token (Agent:Flock:Token or Agent:Flock:TokenFile).")
            : token.Trim();
    }

    private sealed class Session(McpClient client, IReadOnlyDictionary<string, AIFunction> tools) : IFlockSession
    {
        public IReadOnlyDictionary<string, AIFunction> ReadTools => tools;

        public async Task AddNoteAsync(NoteDraft note, CancellationToken cancellationToken)
        {
            var arguments = new Dictionary<string, object?>
            {
                ["text"] = note.Text,
                ["requestId"] = note.Target.RequestId,
                ["purl"] = note.Target.Purl,
                ["evidence"] = note.Evidence,
                ["idempotencyKey"] = note.IdempotencyKey,
            };
            if (note.Assessment is { } draft)
            {
                arguments["draftAdvisoryIds"] = draft.AdvisoryIds;
                arguments["draftRationale"] = draft.Rationale;
                arguments["draftDays"] = draft.Days;
            }

            var result = await client.CallToolAsync(AddNoteTool, arguments, cancellationToken: cancellationToken);
            if (result.IsError == true)
            {
                var message = string.Join(" ", result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(c => c.Text));
                throw new FlockRefusedException($"flock refused the note: {message}");
            }
        }

        public ValueTask DisposeAsync() => client.DisposeAsync();
    }
}

/// <summary>flock answered, and said no.</summary>
public sealed class FlockRefusedException(string message) : Exception(message);

