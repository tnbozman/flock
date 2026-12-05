using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace Flock.Agent.Skills;

/// <summary>The skills the agent has, and which of them an event starts.</summary>
public interface ISkillCatalog
{
    /// <summary>Every enabled skill: the base skills, with the custom folder's replacing those of the same name.</summary>
    Task<IReadOnlyList<Skill>> LoadAsync(CancellationToken cancellationToken);

    /// <summary>The skills whose <c>metadata.flock-events</c> name <paramref name="kind"/>. Routing is never left to a model.</summary>
    Task<IReadOnlyList<Skill>> ForEventAsync(string kind, CancellationToken cancellationToken);
}

/// <summary>
/// Reads skills with Agent Framework's own Agent Skills loader, afresh on every call, so a changed mounted folder
/// takes effect on the next event without a restart and nothing is held between runs. No script runner is ever
/// given to it: skills are instructions and reference files only.
/// </summary>
public sealed partial class SkillCatalog(IOptions<AgentOptions> options, ILoggerFactory loggers) : ISkillCatalog
{
    private readonly ILogger logger = loggers.CreateLogger<SkillCatalog>();

    public async Task<IReadOnlyList<Skill>> LoadAsync(CancellationToken cancellationToken)
    {
        var folders = options.Value.Skills;
        var skills = new Dictionary<string, Skill>(StringComparer.Ordinal);
        foreach (var skill in await ReadAsync(Resolve(folders.Base), SkillOrigin.Base, cancellationToken))
        {
            skills[skill.Name] = skill;
        }

        if (!string.IsNullOrWhiteSpace(folders.Custom))
        {
            foreach (var skill in await ReadAsync(Resolve(folders.Custom), SkillOrigin.Custom, cancellationToken))
            {
                if (skills.ContainsKey(skill.Name))
                {
                    LogReplaced(logger, skill.Name);
                }

                skills[skill.Name] = skill;
            }
        }

        foreach (var name in folders.Disabled)
        {
            skills.Remove(name.Trim());
        }

        return [.. skills.Values.OrderBy(s => s.Name, StringComparer.Ordinal)];
    }

    public async Task<IReadOnlyList<Skill>> ForEventAsync(string kind, CancellationToken cancellationToken) =>
        [.. (await LoadAsync(cancellationToken)).Where(s => s.Events.Contains(kind))];

    private async Task<IReadOnlyList<Skill>> ReadAsync(string folder, SkillOrigin origin, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(folder))
        {
            if (origin == SkillOrigin.Base)
            {
                LogNoFolder(logger, folder);
            }

            return [];
        }

        // Scripts are switched off twice over: no extension counts as a script, and no runner is registered.
        using var source = new AgentFileSkillsSource(
            folder,
            scriptRunner: null,
            new AgentFileSkillsSourceOptions { AllowedScriptExtensions = [], SearchDepth = 1 },
            loggers);
        var found = await source.GetSkillsAsync(new AgentSkillsSourceContext(LoaderAgent, null!), cancellationToken);
        var skills = new List<Skill>();
        foreach (var definition in found)
        {
            var front = definition.Frontmatter;
            var events = Words(Meta(front, Skill.EventsKey));
            if (events.Count == 0)
            {
                LogNoEvents(logger, front.Name, folder);
            }

            var instructions = StripFrontmatter(await definition.GetContentAsync(cancellationToken));
            skills.Add(new Skill(front.Name, front.Description, events, Words(front.AllowedTools), NullIfBlank(Meta(front, Skill.ModelKey)), instructions, origin, definition)
            {
                DraftsAssessments = Words(Meta(front, Skill.DraftsKey)).Contains("assessment"),
            });
        }

        return skills;
    }

    private static string Resolve(string folder) =>
        Path.IsPathRooted(folder) ? folder : Path.Combine(AppContext.BaseDirectory, folder);

    private static string? Meta(AgentSkillFrontmatter front, string key) =>
        front.Metadata is not null && front.Metadata.TryGetValue(key, out var value) ? value?.ToString() : null;

    private static HashSet<string> Words(string? text) =>
        new((text ?? "").Split([' ', ',', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal);

    private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>The body of a SKILL.md, without its frontmatter: the model is given the instructions, not the routing.</summary>
    internal static string StripFrontmatter(string content)
    {
        var text = content.Replace("\r\n", "\n", StringComparison.Ordinal).TrimStart();
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
        {
            return text.Trim();
        }

        var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0)
        {
            return text.Trim();
        }

        var after = text.IndexOf('\n', end + 4);
        return after < 0 ? "" : text[(after + 1)..].Trim();
    }

    // The loader wants an agent for context; it only reads files, so one that can't talk is enough.
    private static readonly AIAgent LoaderAgent = new ChatClientAgent(new SilentChatClient());

    private sealed class SilentChatClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The skill loader never talks to a model.");

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The skill loader never talks to a model.");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    [LoggerMessage(EventId = 13101, Level = LogLevel.Information, Message = "Skill {Skill} from the custom folder replaces the base skill")]
    private static partial void LogReplaced(ILogger logger, string skill);

    [LoggerMessage(EventId = 13102, Level = LogLevel.Warning, Message = "Skill {Skill} in {Folder} names no flock-events, so no event starts it")]
    private static partial void LogNoEvents(ILogger logger, string skill, string folder);

    [LoggerMessage(EventId = 13103, Level = LogLevel.Warning, Message = "The base skills folder {Folder} doesn't exist")]
    private static partial void LogNoFolder(ILogger logger, string folder);
}
