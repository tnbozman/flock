using Microsoft.Agents.AI;

namespace Flock.Agent.Skills;

/// <summary>Where a skill came from: shipped in the image, or the organisation's mounted folder.</summary>
public enum SkillOrigin
{
    Base,
    Custom,
}

/// <summary>
/// One behaviour of the agent: a folder with a <c>SKILL.md</c> in the Agent Skills format. flock reads three of
/// the format's optional fields: <c>allowed-tools</c> (the flock MCP tools the skill may call),
/// <c>metadata.flock-events</c> (the event kinds that start it) and <c>metadata.model</c> (a model other than the
/// default).
/// </summary>
public sealed record Skill(
    string Name,
    string Description,
    IReadOnlySet<string> Events,
    IReadOnlySet<string> AllowedTools,
    string? Model,
    string Instructions,
    SkillOrigin Origin,
    AgentSkill Definition)
{
    public const string EventsKey = "flock-events";
    public const string ModelKey = "model";
}
