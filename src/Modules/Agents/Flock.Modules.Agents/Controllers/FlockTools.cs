using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Agents.Contracts;
using Flock.Modules.Agents.Services;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Flock.Modules.Agents.Controllers;

/// <summary>
/// flock's MCP tools, served statelessly at <c>/mcp</c>. Each is a thin call to a contract another module already
/// answers for its own screens, under a named policy. They read, ask for packages and add notes; there is no tool
/// that approves, rejects or assesses, and the architecture tests keep it so.
/// </summary>
[McpServerToolType]
[Authorize(Policy = FlockPolicies.ReadFlock)]
public sealed class FlockTools(ISender sender, INoteService notes, IHttpContextAccessor http)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [McpServerTool(Name = "check_package", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Where a package version stands in the flock: Approved (installable), Quarantined (a severe advisory), Rejected, MissingUpstream (a lost sheep) or Unknown (nobody has asked). Says why, what to use instead, and any request waiting for it.")]
    public async Task<string> CheckPackage(
        [Description("The package version as a package URL, such as pkg:npm/left-pad@1.3.0 or pkg:pypi/requests@2.32.3.")] string purl,
        CancellationToken cancellationToken) =>
        Answer(await sender.SendAsync(new GetPackageStatus(Version(purl).ToString()), cancellationToken));

    [McpServerTool(Name = "get_approved_versions", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The versions of a package that are in the flock and can be installed, with the hash recorded when each was approved.")]
    public async Task<string> GetApprovedVersions(
        [Description("npm, pypi, nuget, maven or oci.")] string ecosystem,
        [Description("The package's name, with its scope or group where it has one, such as @types/node or org.slf4j/slf4j-api.")] string name,
        CancellationToken cancellationToken) =>
        Answer(await sender.SendAsync(new GetApprovedVersions(ecosystem.Trim().ToLowerInvariant(), name.Trim()), cancellationToken));

    [McpServerTool(Name = "get_advisories", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The security advisories affecting a package version (OSV, CISA KEV, EPSS), which are severe enough to quarantine, and any risk a cyber lead accepted.")]
    public async Task<string> GetAdvisories(
        [Description("The package version as a package URL, such as pkg:npm/lodash@4.17.20.")] string purl,
        CancellationToken cancellationToken)
    {
        var parsed = Version(purl);
        return Answer(Unwrap(await sender.SendAsync(new FindAdvisories(parsed.Type, [new AdvisoryQuery(parsed.FullName, parsed.Version!)]), cancellationToken)).SingleOrDefault());
    }

    [McpServerTool(Name = "get_fix_path", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("How to get a quarantined or vulnerable version out of trouble: the version to move to, whether it's in the flock yet, a command that makes the change, and which projects use it.")]
    public async Task<string> GetFixPath(
        [Description("The package version as a package URL.")] string purl,
        CancellationToken cancellationToken) =>
        Answer(Unwrap(await sender.SendAsync(new GetFixPath(Version(purl).ToString()), cancellationToken)));

    [McpServerTool(Name = "find_usage", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Which projects use a package version, for which team, and whether directly or through another package, for shipping or only in development.")]
    public async Task<string> FindUsage(
        [Description("The package version as a package URL.")] string purl,
        CancellationToken cancellationToken)
    {
        var parsed = Version(purl);
        return Answer(await sender.SendAsync(new FindUsage(parsed.Type, parsed.FullName, parsed.Version!), cancellationToken));
    }

    [McpServerTool(Name = "get_request", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("A request for packages: its status, its tier (green, amber, red), every version in its tree with the vet check's signals and evidence, and the decision once a person made it.")]
    public async Task<string> GetRequest(
        [Description("The request's id.")] Guid id,
        CancellationToken cancellationToken) =>
        Answer(await sender.SendAsync(new GetRequest(id), cancellationToken) ?? throw new McpException("flock has no such request."));

    [McpServerTool(Name = "get_notes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The notes people and agents added to a request or a package version, oldest first. Give one of requestId or purl.")]
    public async Task<string> GetNotes(
        [Description("The request's id.")] Guid? requestId = null,
        [Description("The package version as a package URL.")] string? purl = null,
        CancellationToken cancellationToken = default) =>
        Answer(Unwrap(await notes.ListAsync(requestId, purl, cancellationToken)));

    [McpServerTool(Name = "compare_versions", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What changed inside a package between two versions: files added, removed and changed, and what the newer one does that the older one didn't (install scripts, network hosts, starting processes, code built at run time, encoded payloads, native binaries, reading credentials, text addressed to an AI). flock reads both archives in memory and keeps nothing; you get paths, sizes and short findings, never file contents. npm, PyPI, NuGet and Maven.")]
    public async Task<string> CompareVersions(
        [Description("The newer version as a package URL, such as pkg:npm/left-pad@1.3.0.")] string purl,
        [Description("The version to compare it with, such as 1.2.0: usually one already approved (get_approved_versions). Leave it out for the release upstream lists before it.")] string? fromVersion = null,
        CancellationToken cancellationToken = default)
    {
        var parsed = Version(purl);
        return Answer(Unwrap(await sender.SendAsync(new Gateway.Contracts.CompareVersions(parsed.Type, parsed.FullName, parsed.Version!, string.IsNullOrWhiteSpace(fromVersion) ? null : fromVersion.Trim()), cancellationToken)));
    }

    [McpServerTool(Name = "get_assessments", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The risk assessments cyber leads recorded for a package version, newest first: the advisories accepted, why, by whom, until when, whether it is still live, and whether it was recorded from a draft.")]
    public async Task<string> GetAssessments(
        [Description("The package version as a package URL.")] string purl,
        CancellationToken cancellationToken) =>
        Answer(await sender.SendAsync(new ListAssessments(Version(purl).ToString()), cancellationToken));

    [McpServerTool(Name = "request_packages", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Authorize(Policy = FlockPolicies.Request)]
    [Description("Asks for a lockfile's whole tree to join the flock, for a person in flock to review. Versions already in the flock need nothing; green ones join on their own; the rest wait for a team lead, and red ones for a cyber lead's assessment first. This never approves anything.")]
    public async Task<string> RequestPackages(
        [Description("npm, pypi, nuget, maven or oci.")] string ecosystem,
        [Description("The project the packages are for, such as billing-web.")] string project,
        [Description("Why the project needs them, in a sentence the reviewer will read.")] string justification,
        [Description("The lockfile's whole contents: package-lock.json, poetry.lock or uv.lock, packages.lock.json, a Maven dependency list, or an image reference.")] string lockfile,
        [Description("The team it's for, when the token's person is in more than one.")] Guid? teamId = null,
        CancellationToken cancellationToken = default)
    {
        var requester = PersonRef.From(User);
        return Answer(Unwrap(await sender.SendAsync(new SubmitPackageRequest(ecosystem, project, justification, lockfile, teamId, requester.Id, requester.Name), cancellationToken)));
    }

    [McpServerTool(Name = "add_note", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Authorize(Policy = FlockPolicies.Note)]
    [Description("Adds a plain-text note to a request or a package version for the people who decide, labelled as yours. It advises; it decides nothing. A note on one version may carry a draft risk assessment (draftAdvisoryIds, draftRationale, draftDays) that a cyber lead can start from; nothing is accepted until they record it themselves. Pass the id of the event you act on as idempotencyKey, so a note sent twice is stored once.")]
    public async Task<string> AddNote(
        [Description("The note: up to 4,000 characters of plain text. Say what you found and cite the evidence.")] string text,
        [Description("The request it's about.")] Guid? requestId = null,
        [Description("The package version it's about, as a package URL.")] string? purl = null,
        [Description("Ids of the evidence it cites (advisory ids, signal codes), up to 10.")] string[]? evidence = null,
        [Description("The id of the event or task this note answers.")] string? idempotencyKey = null,
        [Description("For a draft risk assessment: the advisories it proposes to accept, which must affect the version and not be malware.")] string[]? draftAdvisoryIds = null,
        [Description("For a draft risk assessment: why the risk might be acceptable, for the cyber lead to check.")] string? draftRationale = null,
        [Description("For a draft risk assessment: how many days the acceptance would last.")] int? draftDays = null,
        CancellationToken cancellationToken = default)
    {
        var draft = draftAdvisoryIds is null && draftRationale is null && draftDays is null
            ? null
            : new AssessmentDraft(draftAdvisoryIds ?? [], draftRationale ?? "", draftDays ?? 0);
        return Answer(Unwrap(await notes.AddAsync(new AddNote(requestId, purl, text, evidence, idempotencyKey, draft), NoteAuthor.From(User), cancellationToken)));
    }

    private System.Security.Claims.ClaimsPrincipal User =>
        http.HttpContext?.User ?? throw new InvalidOperationException("An MCP tool ran outside an HTTP request.");

    private static PackageUrl Version(string purl) =>
        PackageUrl.TryParse(purl?.Trim(), out var parsed) && parsed.Version is not null
            ? parsed
            : throw new McpException("The package URL must look like pkg:<type>/<name>@<version>, such as pkg:npm/left-pad@1.3.0.");

    private static T Unwrap<T>(Result<T> result) =>
        result.IsSuccess ? result.Value! : throw new McpException($"{result.Error!.Message} ({result.Error.Code})");

    private static string Answer<T>(T value) => JsonSerializer.Serialize(value, Json);
}
