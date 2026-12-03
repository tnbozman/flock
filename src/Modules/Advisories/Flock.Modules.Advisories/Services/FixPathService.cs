using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Intake.Contracts;

namespace Flock.Modules.Advisories.Services;

/// <summary>Works out how a version gets out of the sick pen, and how exposed the projects using it are.</summary>
public interface IFixPathService
{
    Task<Result<FixPath>> GetAsync(string purl, CancellationToken cancellationToken);
}

/// <summary>
/// Fix paths: for a package, the lowest newer version that fixes every open advisory, preferring one
/// already in the flock; for an image, the packages inside it to upgrade, with the command for its OS.
/// Reachability comes from how the requests that brought the version in said their projects use it.
/// </summary>
internal sealed class FixPathService(IAdvisoryService advisories, ISender sender) : IFixPathService
{
    private const string Images = "oci";

    public async Task<Result<FixPath>> GetAsync(string purl, CancellationToken cancellationToken)
    {
        if (!PackageUrl.TryParse(purl, out var parsed) || parsed.Version is null)
        {
            return new Error(AdvisoryErrors.InvalidPurl, "The purl must look like pkg:<type>/<name>@<version>.");
        }

        var (ecosystem, name, version) = (parsed.Type, parsed.FullName, parsed.Version);
        var found = await advisories.FindAsync(ecosystem, [new AdvisoryQuery(name, version)], cancellationToken);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var open = found.Value!.Single().Advisories.Where(a => a.Accepted is null).ToList();
        var usage = await sender.SendAsync(new FindUsage(ecosystem, name, version), cancellationToken) ?? [];
        var (reachability, note) = Reach(ecosystem, usage);
        var path = new FixPath(parsed.ToString(), FixKind.NothingToFix, $"No open advisory affects {name}@{version}.", null, null, null,
            reachability, note, [.. usage.Select(u => u.Project).Distinct(StringComparer.Ordinal)], []);
        if (open.Count == 0)
        {
            return path;
        }

        if (open.Any(a => a.Malicious))
        {
            var malware = string.Join(", ", open.Where(a => a.Malicious).Select(a => a.Id));
            return path with
            {
                Kind = FixKind.Remove,
                Summary = $"{name} is malware ({malware}): remove it from every project, and rotate any secrets it could have read. No version of it is safe.",
                Command = RemoveCommand(ecosystem, name),
                Advisories = [.. open.Select(a => new FixedAdvisory(a.Id, a.Severe, null, []))],
            };
        }

        return string.Equals(ecosystem, Images, StringComparison.Ordinal)
            ? Rebuild(path, open)
            : await UpgradeAsync(path, ecosystem, name, version, open, reachability, cancellationToken);
    }

    private async Task<FixPath> UpgradeAsync(
        FixPath path, string ecosystem, string name, string version, List<Advisory> open, Reachability reachability, CancellationToken cancellationToken)
    {
        var fixes = open.Select(a => new FixedAdvisory(
            a.Id,
            a.Severe,
            a.FixedIn.Where(f => VersionOrder.Instance.Compare(f, version) > 0).Order(VersionOrder.Instance).FirstOrDefault(),
            [])).ToList();
        path = path with { Advisories = fixes };

        var unfixed = fixes.Where(f => f.FixedIn is null).Select(f => f.Id).ToList();
        if (unfixed.Count > 0)
        {
            return path with
            {
                Kind = FixKind.NoFixYet,
                Summary = $"No release of {name} fixes {Ids(unfixed)} yet. A cyber lead can assess the risk in flock, or replace {name}.",
            };
        }

        var target = fixes.Select(f => f.FixedIn!).Max(VersionOrder.Instance)!;
        var ids = Ids([.. fixes.Select(f => f.Id)]);

        // A fixed version already in the flock is the cheapest way out: no request, no review.
        var inFlock = (await sender.SendAsync(new GetApprovedVersions(ecosystem, name), cancellationToken) ?? [])
            .Select(a => a.Version)
            .Where(v => VersionOrder.Instance.Compare(v, target) >= 0)
            .Order(VersionOrder.Instance)
            .FirstOrDefault();
        FixStanding standing;
        string summary;
        if (inFlock is not null)
        {
            (target, standing, summary) = (inFlock, FixStanding.InFlock, $"Upgrade to {name}@{inFlock}: it fixes {ids} and is already in the flock.");
        }
        else
        {
            var state = (await sender.SendAsync(new GetVersionStates([new PackageKey(ecosystem, name, target)]), cancellationToken) ?? []).SingleOrDefault()?.State ?? PackageState.Unknown;
            if (state is PackageState.Quarantined or PackageState.MissingUpstream or PackageState.Rejected)
            {
                (standing, summary) = (FixStanding.Blocked,
                    $"{name}@{target} fixes {ids}, but flock has it {Describe(state)} too. A cyber lead can assess the risk in flock, or replace {name}.");
            }
            else if (await sender.SendAsync(new FindPendingRequest(ecosystem, name, target), cancellationToken) is not null)
            {
                (standing, summary) = (FixStanding.Requested, $"Upgrade to {name}@{target}, which fixes {ids}. A request for it is waiting for review.");
            }
            else
            {
                (standing, summary) = (FixStanding.NotRequested, $"Upgrade to {name}@{target}, which fixes {ids}. It isn't in the flock yet, so ask for it first.");
            }
        }

        if (reachability == Reachability.Transitive && standing != FixStanding.Blocked)
        {
            summary += $" It comes in through another package: update that package, or pin {name} to {target}.";
        }

        return path with
        {
            Kind = FixKind.Upgrade,
            Summary = summary,
            Command = standing == FixStanding.Blocked ? null : UpgradeCommand(ecosystem, name, target, reachability),
            Target = PackageUrl.Create(ecosystem, name, target).ToString(),
            Standing = standing,
        };
    }

    private static FixPath Rebuild(FixPath path, List<Advisory> open)
    {
        var components = open.SelectMany(a => a.Components).Distinct().ToList();
        var fixable = components.Where(c => c.FixedVersion is not null).ToList();
        var unfixed = open.Where(a => a.Components.All(c => c.FixedVersion is null)).Select(a => a.Id).ToList();
        path = path with
        {
            Advisories = [.. open.Select(a => new FixedAdvisory(
                a.Id, a.Severe, a.Components.Select(c => c.FixedVersion).FirstOrDefault(f => f is not null), [.. a.Components.Select(c => c.ToString())]))],
        };

        if (fixable.Count == 0)
        {
            return path with
            {
                Kind = FixKind.NoFixYet,
                Summary = $"Nothing fixes {Ids(unfixed)} in this image's packages yet. A cyber lead can assess the risk in flock, or use another image.",
            };
        }

        var upgrades = fixable
            .GroupBy(c => c.Name, StringComparer.Ordinal)
            .Select(g => $"{g.Key} to {g.Select(c => c.FixedVersion!.Split(',')[0].Trim()).Max(VersionOrder.Instance)}")
            .Order(StringComparer.Ordinal)
            .ToList();
        var shown = upgrades.Count > 4 ? $"{string.Join(", ", upgrades.Take(4))} and {upgrades.Count - 4} more" : string.Join(", ", upgrades);
        var summary = $"Rebuild the image on a patched base image, or upgrade {upgrades.Count} {(upgrades.Count == 1 ? "package" : "packages")} in it ({shown}), then ask for the new digest in flock.";
        if (unfixed.Count > 0)
        {
            summary += $" Nothing fixes {Ids(unfixed)} yet.";
        }

        return path with { Kind = FixKind.Rebuild, Summary = summary, Command = OsCommand(fixable) };
    }

    private static (Reachability, string) Reach(string ecosystem, IReadOnlyList<PackageUsage> usage)
    {
        static string Projects(IEnumerable<PackageUsage> u)
        {
            var names = u.Select(x => x.Project).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            return names.Count > 3 ? $"{string.Join(", ", names.Take(3))} and {names.Count - 3} more" : string.Join(", ", names);
        }

        if (usage.Count == 0)
        {
            return (Reachability.Unknown, "No request in flock says how a project uses it.");
        }

        var direct = usage.Where(u => u.Direct && !u.Development).ToList();
        if (direct.Count > 0)
        {
            return (Reachability.Direct, string.Equals(ecosystem, Images, StringComparison.Ordinal)
                ? $"{Projects(direct)} {(direct.Select(u => u.Project).Distinct().Count() == 1 ? "runs" : "run")} this image."
                : $"{Projects(direct)} {(direct.Select(u => u.Project).Distinct().Count() == 1 ? "depends on it directly and ships" : "depend on it directly and ship")} it.");
        }

        var shipped = usage.Where(u => !u.Development).ToList();
        return shipped.Count > 0
            ? (Reachability.Transitive, $"{Projects(shipped)} {(shipped.Select(u => u.Project).Distinct().Count() == 1 ? "ships" : "ship")} it through another package.")
            : (Reachability.DevelopmentOnly, $"Only development tooling in {Projects(usage)} needs it; it doesn't ship.");
    }

    private static string? UpgradeCommand(string ecosystem, string name, string target, Reachability reachability) => ecosystem switch
    {
        "npm" when reachability == Reachability.Transitive => $"npm pkg set \"overrides.{name}={target}\" && npm install",
        "npm" when reachability == Reachability.DevelopmentOnly => $"npm install --save-dev {name}@{target}",
        "npm" => $"npm install {name}@{target}",
        "pypi" => $"pip install \"{name}=={target}\"",
        "nuget" => $"dotnet add package {name} --version {target}",

        // Versions Maven Plugin; a transitive one is pinned in dependencyManagement (or a Gradle constraint) by hand.
        "maven" when reachability != Reachability.Transitive => $"mvn versions:use-dep-version -Dincludes={name.Replace('/', ':')} -DdepVersion={target} -DforceVersion=true",
        _ => null,
    };

    private static string? RemoveCommand(string ecosystem, string name) => ecosystem switch
    {
        "npm" => $"npm uninstall {name}",
        "pypi" => $"pip uninstall {name}",
        "nuget" => $"dotnet remove package {name}",
        _ => null,
    };

    /// <summary>The upgrade command for the image's OS, for the packages its OS package manager owns.</summary>
    private static string? OsCommand(List<AffectedComponent> fixable)
    {
        var family = fixable.GroupBy(c => c.Type.ToLowerInvariant()).OrderByDescending(g => g.Count()).First();
        var names = string.Join(' ', family.Select(c => c.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        return family.Key switch
        {
            "alpine" or "wolfi" or "chainguard" => $"apk upgrade --no-cache {names}",
            "debian" or "ubuntu" => $"apt-get update && apt-get install -y --only-upgrade {names}",
            "redhat" or "centos" or "rocky" or "alma" or "amazon" or "oracle" or "fedora" => $"dnf upgrade -y {names}",
            "cbl-mariner" or "azurelinux" => $"tdnf upgrade -y {names}",
            _ => null,
        };
    }

    private static string Ids(List<string> ids) =>
        ids.Count > 3 ? $"{string.Join(", ", ids.Take(3))} and {ids.Count - 3} more" : string.Join(", ", ids);

    private static string Describe(PackageState state) => state switch
    {
        PackageState.Quarantined => "quarantined",
        PackageState.MissingUpstream => "as gone upstream",
        _ => "rejected",
    };
}
