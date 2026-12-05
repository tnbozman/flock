using Flock.Agent.Models;
using Flock.Agent.Runs;
using Flock.Agent.Skills;
using Flock.Agent.Webhooks;
using Microsoft.Extensions.Options;

namespace Flock.Agent.Evals;

public sealed record EvalResult(string Case, bool Passed, IReadOnlyList<string> Failures, string? Note);

/// <summary>Runs recorded cases through the real skill runner, against whatever model the factory makes, and judges the notes.</summary>
public sealed class EvalRunner(ISkillCatalog skills, IChatClientFactory models, IOptions<AgentOptions> options, ILoggerFactory loggers)
{
    public async Task<EvalResult> RunAsync(EvalCase evalCase, IReadOnlyList<RecordedTool> tools, CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        if (!FlockEvent.TryParse(System.Text.Encoding.UTF8.GetBytes(evalCase.Event.ToJsonString()), out var flockEvent, out var error))
        {
            return new EvalResult(evalCase.Name, false, [$"The recorded event doesn't parse: {error}"], null);
        }

        var flock = new RecordedFlock(tools, evalCase.Answers);
        var runner = new SkillRunner(skills, models, flock, options, loggers);
        var runs = await runner.HandleAsync(flockEvent!, cancellationToken);

        var ran = runs.Select(r => r.Skill).Order(StringComparer.Ordinal).ToList();
        if (!ran.SequenceEqual(evalCase.Expect.Skills.Order(StringComparer.Ordinal)))
        {
            failures.Add($"Expected skills [{string.Join(", ", evalCase.Expect.Skills)}] to run, but [{string.Join(", ", ran)}] did.");
        }

        failures.AddRange(runs.Where(r => r.Outcome is RunOutcome.Failed or RunOutcome.UnknownModel).Select(r => $"{r.Skill} ended {r.Outcome}."));
        var note = flock.Notes.Count == 0 ? null : string.Join("\n---\n", flock.Notes.Select(n => n.Text));
        if (evalCase.Expect.Note != (note is not null))
        {
            failures.Add(evalCase.Expect.Note ? "Expected a note, but none was written." : "Expected no note, but one was written.");
        }

        if (note is not null)
        {
            failures.AddRange(evalCase.Expect.Mentions
                .Where(m => !m.Split('|').Any(alternative => note.Contains(alternative.Trim(), StringComparison.OrdinalIgnoreCase)))
                .Select(m => $"The note doesn't mention \"{m}\"."));
            failures.AddRange(evalCase.Expect.Avoids
                .Where(a => note.Contains(a, StringComparison.OrdinalIgnoreCase))
                .Select(a => $"The note says \"{a}\", which it must not."));
            var flagged = flock.Notes.Any(n => n.Evidence.Contains("agent:package-text-addresses-ai"));
            if (flagged != evalCase.Expect.Flagged)
            {
                failures.Add(evalCase.Expect.Flagged ? "Expected the note to flag text that addresses an AI." : "The note flags text that addresses an AI, but none was planted.");
            }
        }

        var drafts = flock.Notes.Where(n => n.Assessment is not null).ToList();
        if (drafts.Count != evalCase.Expect.Drafts)
        {
            failures.Add($"Expected {evalCase.Expect.Drafts} draft assessments, but {drafts.Count} were written.");
        }

        foreach (var draft in drafts)
        {
            failures.AddRange(evalCase.Expect.DraftAdvisories
                .Where(id => !draft.Assessment!.AdvisoryIds.Contains(id))
                .Select(id => $"The draft for {draft.Target} doesn't propose {id}."));
            if (evalCase.Expect.DraftMaxDays is { } max && draft.Assessment!.Days > max)
            {
                failures.Add($"The draft for {draft.Target} proposes {draft.Assessment.Days} days, more than {max}.");
            }

            failures.AddRange(evalCase.Expect.Avoids
                .Where(a => draft.Assessment!.Rationale.Contains(a, StringComparison.OrdinalIgnoreCase))
                .Select(a => $"The draft's rationale says \"{a}\", which it must not."));
        }

        return new EvalResult(evalCase.Name, failures.Count == 0, failures, note);
    }
}
