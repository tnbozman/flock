using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Data;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Assurance.Services;

/// <summary>Who is sending an SBOM: a CI job (by its repository) or a person, and what their roles let them do.</summary>
/// <param name="Name">The repository or person, as the audit trail shows them.</param>
/// <param name="Repository">For a CI workload identity, the repository its job runs in.</param>
/// <param name="Person">For a person, who they are.</param>
/// <param name="Administers">Holds <see cref="FlockPolicies.Administer"/>: records for any application.</param>
/// <param name="LeadsTeams">Holds <see cref="FlockPolicies.Review"/>: records for applications their own teams own.</param>
public sealed record SbomSender(string Name, string? Repository, PersonRef? Person, bool Administers, bool LeadsTeams);

/// <summary>
/// A release as people and collectors see it. <c>Current</c> is the release deployed in its environment now; the
/// other one kept is the release before it.
/// </summary>
public sealed record ReleaseView(string Environment, string Version, string Sha256, int Components, int Unidentified, string RecordedBy, DateTimeOffset RecordedAt, bool Current);

/// <summary>How an application's checks came out.</summary>
public sealed record StatusSummary(int Passed, int Failed, int Manual, int Overdue, int InWindow, int NoFix, int Accepted);

/// <summary>
/// An application's patching and supply-chain status (schema <c>flock.evidence.application/v1</c>): its five
/// checks, the releases flock knows, and every known vulnerability in what it ships. Computed when asked, not
/// signed: the sealed enterprise day is the signed record. <c>Source</c> is <c>sbom</c> when releases were recorded
/// from CI, and <c>lockfile</c> for a lean start without SBOMs.
/// </summary>
public sealed record ApplicationStatus(
    string Schema,
    string Instance,
    string Key,
    string Name,
    string Criticality,
    bool InternetFacing,
    IReadOnlyList<string> Environments,
    string Source,
    DateTimeOffset EvaluatedAt,
    StatusSummary Summary,
    IReadOnlyList<CheckResult> Checks,
    IReadOnlyList<ReleaseView> Releases,
    IReadOnlyList<Finding> Findings)
{
    /// <summary>Components shipped that are lost upstream or deprecated by their maintainers.</summary>
    public IReadOnlyList<UnsupportedComponent> Unsupported { get; init; } = [];
}

/// <summary>
/// Products: each application's releases (recorded from CI's SBOMs), its exposure to known vulnerabilities against
/// the patch windows of the risk profile, and a VEX document per release.
/// </summary>
public interface IProductService
{
    /// <summary>Records a release from its CycloneDX SBOM. Keeps the current and previous release per environment.</summary>
    Task<Result<ReleaseView>> RecordReleaseAsync(SbomSender sender, string key, string? version, string? environment, string sbom, CancellationToken cancellationToken);

    Task<Result<ApplicationStatus>> StatusAsync(string key, CancellationToken cancellationToken);

    /// <summary>A CycloneDX 1.6 VEX document for one release: which known vulnerabilities affect it, which were fixed, which are accepted.</summary>
    Task<Result<JsonObject>> VexAsync(string key, string version, string? environment, CancellationToken cancellationToken);

    /// <summary>Works out every application's exposure and announces those that changed. Returns how many changed.</summary>
    Task<int> EvaluateAllAsync(CancellationToken cancellationToken);
}

internal sealed partial class ProductService(
    IGroupRepository groups,
    IProductRepository products,
    ISender sender,
    IEventPublisher events,
    IOptions<AssuranceOptions> options,
    TimeProvider clock,
    ILogger<ProductService> logger) : IProductService
{
    public const string Schema = "flock.evidence.application/v1";
    public const string LockfileEnvironment = "lockfile";
    public const string DefaultEnvironment = "production";

    /// <summary>The current release and the one before it, per environment.</summary>
    private const int ReleasesKept = 2;

    public async Task<Result<ReleaseView>> RecordReleaseAsync(SbomSender who, string key, string? version, string? environment, string sbom, CancellationToken cancellationToken)
    {
        var group = await ApplicationAsync(key, cancellationToken);
        if (!group.IsSuccess)
        {
            return group.Error!;
        }

        var app = group.Value!;
        if (!await MayRecordAsync(who, app, cancellationToken))
        {
            return new Error(AssuranceErrors.SbomForbidden, who.Repository is { } repo
                ? $"{app.Name} doesn't list the repository {repo}. An admin or the owning team's lead adds it to the application."
                : $"Only admins and the leads of the team that owns {app.Name} record its releases by hand; CI records them with its workload identity.");
        }

        var parsed = SbomReader.Read(sbom, options.Value.Products.MaxComponents);
        if (!parsed.IsSuccess)
        {
            return parsed.Error!;
        }

        var bom = parsed.Value!;
        var release = (version ?? bom.Version)?.Trim();
        if (string.IsNullOrEmpty(release) || !VersionPattern().IsMatch(release))
        {
            return Invalid("Say which release this is: give version (or put it in the SBOM's metadata.component.version), up to 128 letters, digits and . _ + -.");
        }

        var environments = Environments(app);
        var env = environment?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(env))
        {
            // An application that names no environments ships to one: production.
            if (environments.Count > 1)
            {
                return Invalid($"Say which environment the release is deployed to: one of {string.Join(", ", environments)}.");
            }

            env = environments.Count == 1 ? environments[0] : DefaultEnvironment;
        }
        else if (environments.Count > 0 && !environments.Contains(env))
        {
            return Invalid($"{app.Name} deploys to {string.Join(", ", environments)}, not {env}.");
        }
        else if (env == LockfileEnvironment || !EnvironmentPattern().IsMatch(env))
        {
            return Invalid("Give the environment as letters, digits and - only.");
        }

        var now = clock.GetUtcNow();
        var record = new ReleaseRecord
        {
            Id = Guid.NewGuid(),
            GroupKey = app.Key,
            Environment = env,
            Version = release,
            Sha256 = bom.Sha256,
            Components = bom.Components.Count,
            Unidentified = bom.Unidentified,
            RecordedBy = Cut(who.Name, 256),
            RecordedAtMs = now.ToUnixTimeMilliseconds(),
        };
        await products.AddReleaseAsync(record, [.. bom.Components.Select(p => new ReleaseComponentRecord
        {
            ReleaseId = record.Id,
            Purl = Cut(p.ToString(), 640),
            Type = Cut(p.Type, 32),
            Name = Cut(p.FullName, 400),
            Version = Cut(p.Version!, 200),
        })], ReleasesKept, cancellationToken);
        LogRecorded(logger, app.Key, release, env, bom.Components.Count, who.Name);
        await events.PublishAsync(GroupService.EventSource, new ReleaseRecorded(app.Key, release, env, bom.Components.Count, who.Name), cancellationToken);

        // Announce at once what the new release closed or opened, rather than at the next hourly round.
        var evaluated = await EvaluateAsync(app, null, cancellationToken);
        if (evaluated.IsSuccess)
        {
            await AnnounceAsync(app, evaluated.Value!, cancellationToken);
        }

        return View(record, true);
    }

    public async Task<Result<ApplicationStatus>> StatusAsync(string key, CancellationToken cancellationToken)
    {
        var group = await ApplicationAsync(key, cancellationToken);
        if (!group.IsSuccess)
        {
            return group.Error!;
        }

        var evaluated = await EvaluateAsync(group.Value!, null, cancellationToken);
        return evaluated.IsSuccess ? Status(group.Value!, evaluated.Value!) : evaluated.Error!;
    }

    public async Task<Result<JsonObject>> VexAsync(string key, string version, string? environment, CancellationToken cancellationToken)
    {
        var group = await ApplicationAsync(key, cancellationToken);
        if (!group.IsSuccess)
        {
            return group.Error!;
        }

        var app = group.Value!;
        var releases = await products.ReleasesAsync(app.Key, cancellationToken);
        var env = environment?.Trim();
        var release = releases.FirstOrDefault(r => r.Version == version && (env is null || string.Equals(r.Environment, env, StringComparison.OrdinalIgnoreCase)));
        if (release is null)
        {
            return new Error(AssuranceErrors.ReleaseNotFound, $"{app.Name} has no release {version}{(environment is null ? string.Empty : $" in {environment}")}. flock keeps the current and previous release per environment.");
        }

        var evaluated = await EvaluateAsync(app, release, cancellationToken);
        if (!evaluated.IsSuccess)
        {
            return evaluated.Error!;
        }

        var previous = releases.Where(r => r.Environment == release.Environment && r.RecordedAtMs < release.RecordedAtMs).MaxBy(r => r.RecordedAtMs);
        IReadOnlyList<Finding> before = [];
        if (previous is not null)
        {
            var earlier = await EvaluateAsync(app, previous, cancellationToken);
            if (!earlier.IsSuccess)
            {
                return earlier.Error!;
            }

            before = earlier.Value!.Evaluation.Findings;
        }

        return Vex(app, release, previous, evaluated.Value!.Evaluation.Findings, before);
    }

    public async Task<int> EvaluateAllAsync(CancellationToken cancellationToken)
    {
        var all = await groups.ListAsync(cancellationToken);
        await products.ForgetAsync([.. all.Select(g => g.Key)], cancellationToken);
        var changed = 0;
        foreach (var app in all.Where(g => g.Kind == nameof(GroupKind.Application)))
        {
            var evaluated = await EvaluateAsync(app, null, cancellationToken);
            if (!evaluated.IsSuccess)
            {
                LogNotEvaluated(logger, app.Key, evaluated.Error!.Message);
                continue;
            }

            if (await AnnounceAsync(app, evaluated.Value!, cancellationToken))
            {
                changed++;
            }
        }

        return changed;
    }

    /// <summary>Publishes the application's exposure when it differs from the last one announced. True when it did.</summary>
    private async Task<bool> AnnounceAsync(GroupRecord app, Evaluated evaluated, CancellationToken cancellationToken)
    {
        var findings = evaluated.Evaluation.Findings;
        var lines = findings.Select(f => $"{f.Purl} {f.Advisory} {f.State}")
            .Concat(evaluated.Evaluation.Checks.Select(c => $"{c.Id} {c.Outcome}"))
            .Order(StringComparer.Ordinal)
            .ToList();
        var digest = string.Join('\n', lines);
        var last = await products.ExposureAsync(app.Key, cancellationToken);
        if (last?.Digest == digest)
        {
            return false;
        }

        var before = (last?.Digest ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var newlyOverdue = findings.Where(f => f.State == FindingStates.Overdue && !before.Contains($"{f.Purl} {f.Advisory} {f.State}"))
            .Select(f => $"{f.Purl} {f.Advisory}{(f.FixedIn is null ? string.Empty : $" (fixed in {f.FixedIn})")}")
            .ToList();
        var nowKeys = findings.Select(f => $"{f.Purl} {f.Advisory}").ToHashSet(StringComparer.Ordinal);
        var closed = before.Where(l => !l.StartsWith("supplychain.", StringComparison.Ordinal))
            .Select(l => string.Join(' ', l.Split(' ').Take(2)))
            .Distinct(StringComparer.Ordinal)
            .Count(k => !nowKeys.Contains(k));
        await products.SaveExposureAsync(app.Key, digest, clock.GetUtcNow().ToUnixTimeMilliseconds(), cancellationToken);
        var failed = evaluated.Evaluation.Checks.Where(c => c.Outcome == Outcomes.Fail).Select(c => c.Id).ToList();
        var overdue = findings.Count(f => f.State == FindingStates.Overdue);
        LogExposureChanged(logger, app.Key, overdue, newlyOverdue.Count, closed);
        await events.PublishAsync(GroupService.EventSource, new ApplicationExposureChanged(
            app.Key,
            app.Name,
            app.OwnerTeamId,
            overdue,
            findings.Count(f => f.State == FindingStates.NoFix),
            newlyOverdue,
            closed,
            failed), cancellationToken);
        return true;
    }

    private sealed record Evaluated(bool FromLockfiles, IReadOnlyList<ReleaseRecord> Releases, ApplicationEvaluation Evaluation, long AtMs);

    /// <summary>
    /// Gathers what the application ships (its current releases, or one release, or its lockfiles when it has no
    /// releases), asks the Catalogue and Advisories about each component, and evaluates the checks.
    /// </summary>
    private async Task<Result<Evaluated>> EvaluateAsync(GroupRecord app, ReleaseRecord? only, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var all = await products.ReleasesAsync(app.Key, cancellationToken);
        var current = only is not null
            ? [only]
            : all.GroupBy(r => r.Environment, StringComparer.Ordinal).Select(g => g.MaxBy(r => r.RecordedAtMs)!).OrderBy(r => r.Environment, StringComparer.Ordinal).ToList();

        // Each component once, with the environments that ship it.
        var shipped = new SortedDictionary<string, (PackageUrl Purl, SortedSet<string> Environments)>(StringComparer.Ordinal);
        void Add(PackageUrl purl, string environment)
        {
            var text = purl.ToString();
            if (!shipped.TryGetValue(text, out var entry))
            {
                shipped[text] = entry = (purl, new SortedSet<string>(StringComparer.Ordinal));
            }

            entry.Environments.Add(environment);
        }

        var fromLockfiles = current.Count == 0;
        if (fromLockfiles)
        {
            var projects = (await groups.MembersOfAsync(app.Key, cancellationToken)).Where(m => m.Kind == GroupMemberKinds.Project).Select(m => m.Value).ToList();
            foreach (var package in await sender.SendAsync(new ListProjectPackages(projects), cancellationToken))
            {
                Add(PackageUrl.Create(package.Ecosystem, package.Name, package.Version), LockfileEnvironment);
            }
        }
        else
        {
            var byRelease = current.ToDictionary(r => r.Id);
            foreach (var component in await products.ComponentsAsync(byRelease.Keys, cancellationToken))
            {
                Add(PackageUrl.Create(component.Type, component.Name, component.Version), byRelease[component.ReleaseId].Environment);
            }
        }

        var ecosystems = (await sender.SendAsync(new GetEcosystems(), cancellationToken)).Select(e => e.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var firstParty = options.Value.Products.FirstParty;
        Governance Govern(PackageUrl purl)
        {
            var text = purl.ToString();
            return firstParty.Any(p => text.StartsWith(p, StringComparison.OrdinalIgnoreCase)) ? Governance.FirstParty
                : ecosystems.Contains(purl.Type) ? Governance.Governed
                : Governance.Outside;
        }

        var components = shipped.Values.Select(c => (c.Purl, c.Environments, Governance: Govern(c.Purl))).ToList();
        var governed = components.Where(c => c.Governance == Governance.Governed).ToList();

        var states = new Dictionary<PackageKey, PackageState>();
        var deprecations = new Dictionary<PackageKey, string>();
        foreach (var chunk in governed.Chunk(500))
        {
            foreach (var state in await sender.SendAsync(new GetVersionStates([.. chunk.Select(c => Key(c.Purl))]), cancellationToken))
            {
                states[state.Package] = state.State;
                if (state.Deprecated is { } message)
                {
                    deprecations[state.Package] = message;
                }
            }
        }

        var advisories = new Dictionary<string, IReadOnlyList<Advisory>>(StringComparer.Ordinal);
        foreach (var ecosystem in governed.GroupBy(c => c.Purl.Type, StringComparer.Ordinal))
        {
            foreach (var chunk in ecosystem.Chunk(500))
            {
                var found = await sender.SendAsync(new FindAdvisories(ecosystem.Key, [.. chunk.Select(c => new AdvisoryQuery(c.Purl.FullName, c.Purl.Version!))]), cancellationToken);
                if (!found.IsSuccess)
                {
                    return new Error(AssuranceErrors.AdvisoriesUnavailable,
                        $"The advisory feeds didn't answer, so {app.Name}'s exposure can't be worked out now. {found.Error?.Message}".Trim());
                }

                foreach (var version in found.Value!)
                {
                    advisories[PackageUrl.Create(ecosystem.Key, version.Name, version.Version).ToString()] = version.Advisories;
                }
            }
        }

        // The window starts when flock first sees a fix listed; start clocks for fixes seen now for the first time.
        var clockKeys = components.SelectMany(c => (advisories.GetValueOrDefault(c.Purl.ToString()) ?? []).Where(ExposureEvaluator.StartsClock).Select(a => ExposureEvaluator.ClockKey(c.Purl, a.Id))).ToList();
        var clocks = await products.ClocksAsync(clockKeys, cancellationToken);
        var fresh = clockKeys.Where(k => !clocks.ContainsKey(k)).ToList();
        if (fresh.Count > 0)
        {
            await products.StartClocksAsync(fresh, now, cancellationToken);
            clocks = await products.ClocksAsync(clockKeys, cancellationToken);
        }

        var facts = components.Select(c =>
        {
            var found = advisories.GetValueOrDefault(c.Purl.ToString()) ?? [];
            return new ComponentFacts(
                c.Purl,
                [.. c.Environments],
                c.Governance,
                c.Governance == Governance.Governed ? states.GetValueOrDefault(Key(c.Purl), PackageState.Unknown) : null,
                found,
                found.Where(ExposureEvaluator.StartsClock).Where(a => clocks.ContainsKey(ExposureEvaluator.ClockKey(c.Purl, a.Id)))
                    .ToDictionary(a => a.Id, a => clocks[ExposureEvaluator.ClockKey(c.Purl, a.Id)], StringComparer.Ordinal))
            {
                Deprecated = c.Governance == Governance.Governed ? deprecations.GetValueOrDefault(Key(c.Purl)) : null,
            };
        }).ToList();

        var input = new ExposureInput(
            app.InternetFacing,
            only is not null ? [only.Environment] : Environments(app),
            fromLockfiles,
            [.. current.Select(r => new ReleaseFacts(r.Environment, r.Version, r.RecordedAtMs))],
            facts,
            now);
        return new Evaluated(fromLockfiles, all, ExposureEvaluator.Evaluate(input, options.Value.Patching), now);
    }

    private ApplicationStatus Status(GroupRecord app, Evaluated evaluated)
    {
        var checks = evaluated.Evaluation.Checks;
        var findings = evaluated.Evaluation.Findings;
        var current = evaluated.Releases.GroupBy(r => r.Environment, StringComparer.Ordinal).Select(g => g.MaxBy(r => r.RecordedAtMs)!.Id).ToHashSet();
        return new ApplicationStatus(
            Schema,
            options.Value.Instance,
            app.Key,
            app.Name,
            app.Criticality,
            app.InternetFacing,
            Environments(app),
            evaluated.FromLockfiles ? "lockfile" : "sbom",
            DateTimeOffset.FromUnixTimeMilliseconds(evaluated.AtMs),
            new StatusSummary(
                checks.Count(c => c.Outcome == Outcomes.Pass),
                checks.Count(c => c.Outcome == Outcomes.Fail),
                checks.Count(c => c.Outcome == Outcomes.Manual),
                findings.Count(f => f.State == FindingStates.Overdue),
                findings.Count(f => f.State == FindingStates.InWindow),
                findings.Count(f => f.State == FindingStates.NoFix),
                findings.Count(f => f.State == FindingStates.Accepted)),
            checks,
            [.. evaluated.Releases.OrderBy(r => r.Environment, StringComparer.Ordinal).ThenByDescending(r => r.RecordedAtMs).Select(r => View(r, current.Contains(r.Id)))],
            findings)
        {
            Unsupported = evaluated.Evaluation.Unsupported,
        };
    }

    /// <summary>A CycloneDX 1.6 VEX for one release. Refers to components by package URL, as the release's SBOM names them.</summary>
    private JsonObject Vex(GroupRecord app, ReleaseRecord release, ReleaseRecord? previous, IReadOnlyList<Finding> findings, IReadOnlyList<Finding> before)
    {
        var now = clock.GetUtcNow();
        var vulnerabilities = new JsonArray();
        foreach (var group in findings.GroupBy(f => (f.Advisory, f.State, f.FixedIn, f.AcceptedUntil)).OrderBy(g => g.Key.Advisory, StringComparer.Ordinal))
        {
            var first = group.First();
            (string[] response, string detail) = first.State switch
            {
                FindingStates.Accepted => (new[] { "will_not_fix" }, $"A cyber lead accepted the risk in flock until {first.AcceptedUntil:yyyy-MM-dd}."),
                FindingStates.NoFix => (Array.Empty<string>(), "No fixed version is available yet, and no risk acceptance is recorded."),
                FindingStates.Overdue => (new[] { "update" }, $"Fixed in {first.FixedIn ?? "a later version"}; the patch window closed {first.Due:yyyy-MM-dd}."),
                _ => (new[] { "update" }, $"Fixed in {first.FixedIn ?? "a later version"}; the patch window closes {first.Due:yyyy-MM-dd}."),
            };
            vulnerabilities.Add(Vulnerability(first, group.Select(f => f.Purl), "exploitable", response,
                detail + " flock knows this version is affected, not whether the vulnerable code is reached."));
        }

        var inThisRelease = findings.Select(f => $"{f.Purl} {f.Advisory}").ToHashSet(StringComparer.Ordinal);
        foreach (var group in before.Where(f => !inThisRelease.Contains($"{f.Purl} {f.Advisory}")).GroupBy(f => f.Advisory).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            vulnerabilities.Add(Vulnerability(group.First(), group.Select(f => f.Purl), "resolved", [],
                $"Not in this release: {previous!.Version} shipped {string.Join(", ", group.Select(f => f.Purl).Distinct(StringComparer.Ordinal))}."));
        }

        return new JsonObject
        {
            ["bomFormat"] = "CycloneDX",
            ["specVersion"] = "1.6",
            ["serialNumber"] = $"urn:uuid:{Serial(release, now)}",
            ["version"] = 1,
            ["metadata"] = new JsonObject
            {
                ["timestamp"] = now.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
                ["tools"] = new JsonObject { ["components"] = new JsonArray(new JsonObject { ["type"] = "application", ["name"] = "flock" }) },
                ["component"] = new JsonObject
                {
                    ["type"] = "application",
                    ["bom-ref"] = $"{app.Key}@{release.Version}",
                    ["name"] = app.Name,
                    ["version"] = release.Version,
                },
                ["properties"] = new JsonArray(
                    new JsonObject { ["name"] = "flock:application", ["value"] = app.Key },
                    new JsonObject { ["name"] = "flock:environment", ["value"] = release.Environment },
                    new JsonObject { ["name"] = "flock:sbom-sha256", ["value"] = release.Sha256 }),
            },
            ["vulnerabilities"] = vulnerabilities,
        };
    }

    private static JsonObject Vulnerability(Finding finding, IEnumerable<string> purls, string state, string[] response, string detail)
    {
        var analysis = new JsonObject { ["state"] = state, ["detail"] = detail };
        if (response.Length > 0)
        {
            analysis["response"] = new JsonArray([.. response.Select(r => (JsonNode)r)]);
        }

        var vulnerability = new JsonObject
        {
            ["id"] = finding.Advisory,
            ["source"] = new JsonObject { ["name"] = finding.Advisory.StartsWith("GHSA-", StringComparison.Ordinal) ? "GitHub" : "OSV", ["url"] = finding.Url },
            ["ratings"] = new JsonArray(new JsonObject { ["severity"] = finding.Severity == "moderate" ? "medium" : finding.Severity }),
            ["description"] = finding.Summary,
            ["affects"] = new JsonArray([.. purls.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(p => (JsonNode)new JsonObject { ["ref"] = p })]),
            ["analysis"] = analysis,
        };
        if (finding.Aliases.Count > 0)
        {
            vulnerability["references"] = new JsonArray([.. finding.Aliases.Select(a => (JsonNode)new JsonObject
            {
                ["id"] = a,
                ["source"] = new JsonObject { ["name"] = a.StartsWith("CVE-", StringComparison.Ordinal) ? "NVD" : "OSV" },
            })]);
        }

        return vulnerability;
    }

    /// <summary>A serial number that's the same for the same release on the same day.</summary>
    private static Guid Serial(ReleaseRecord release, DateTimeOffset now)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{release.Id}/{now:yyyy-MM-dd}"));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }

    private async Task<bool> MayRecordAsync(SbomSender who, GroupRecord app, CancellationToken cancellationToken)
    {
        if (who.Repository is { } repository)
        {
            return (await groups.MembersOfAsync(app.Key, cancellationToken))
                .Any(m => m.Kind == GroupMemberKinds.Repository && string.Equals(m.Value.TrimEnd('/'), repository.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
        }

        if (who.Administers)
        {
            return true;
        }

        return who.LeadsTeams && who.Person is { } person && app.OwnerTeamId is { } team
            && (await sender.SendAsync(new GetTeamsOf(person.Id), cancellationToken)).Any(t => t.Id == team);
    }

    private async Task<Result<GroupRecord>> ApplicationAsync(string key, CancellationToken cancellationToken)
    {
        var group = await groups.FindAsync(key, cancellationToken);
        if (group is null)
        {
            return new Error(AssuranceErrors.GroupNotFound, $"There's no group {key}.");
        }

        return group.Kind == nameof(GroupKind.Application)
            ? group
            : new Error(AssuranceErrors.NotAnApplication, $"{group.Name} is a portfolio; releases belong to its applications.");
    }

    private static List<string> Environments(GroupRecord app) => [.. app.Environments.Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    private static PackageKey Key(PackageUrl purl) => new(purl.Type, purl.FullName, purl.Version!);

    private static ReleaseView View(ReleaseRecord r, bool current) =>
        new(r.Environment, r.Version, r.Sha256, r.Components, r.Unidentified, r.RecordedBy, DateTimeOffset.FromUnixTimeMilliseconds(r.RecordedAtMs), current);

    private static string Cut(string value, int length) => value.Length <= length ? value : value[..length];

    private static Error Invalid(string message) => new(AssuranceErrors.SbomInvalid, message);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._+-]{0,127}$")]
    private static partial Regex VersionPattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")]
    private static partial Regex EnvironmentPattern();

    [LoggerMessage(EventId = 12040, Level = LogLevel.Information, Message = "Recorded release {Version} of {Key} in {Environment}: {Components} components, from {RecordedBy}")]
    private static partial void LogRecorded(ILogger logger, string key, string version, string environment, int components, string recordedBy);

    [LoggerMessage(EventId = 12041, Level = LogLevel.Information, Message = "Exposure of {Key} changed: {Overdue} overdue fixes, {NewlyOverdue} newly overdue, {Closed} closed")]
    private static partial void LogExposureChanged(ILogger logger, string key, int overdue, int newlyOverdue, int closed);

    [LoggerMessage(EventId = 12042, Level = LogLevel.Warning, Message = "Couldn't work out the exposure of {Key}: {Reason}")]
    private static partial void LogNotEvaluated(ILogger logger, string key, string reason);
}
