using System.Text;
using Flock.Providers.Sdk;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Flock.Maintenance;

/// <summary>
/// Takes each canary through its provider's real code, the way the gate would: describe it (what intake
/// records), show it in filtered metadata (what a package manager reads), and download it, verifying every
/// byte against the approved hash. Every exception is a result, never a crash and never a pass.
/// </summary>
/// <param name="primary">The registry each ecosystem's provider talks to. Null for the live registries.</param>
public sealed class UpstreamChecks(Func<string, HttpMessageHandler>? primary = null)
{
    /// <summary>How long one canary may take before it counts as a break.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    public async Task<IReadOnlyList<CheckResult>> RunAsync(IEnumerable<Canary> canaries, Drill? drill, CancellationToken cancellationToken)
    {
        var results = new List<CheckResult>();
        foreach (var canary in canaries)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            await using var services = Services(canary, drill);
            var provider = services.GetRequiredService<IEcosystemProvider>();
            results.AddRange(await CheckAsync(canary, provider, timeout.Token));
        }

        return results;
    }

    private ServiceProvider Services(Canary canary, Drill? drill)
    {
        var services = new ServiceCollection();
        canary.Register(services, new ConfigurationBuilder().Build());
        services.ConfigureAll<HttpClientFactoryOptions>(o => o.HttpMessageHandlerBuilderActions.Add(b =>
        {
            if (primary is not null)
            {
                b.PrimaryHandler = primary(canary.Ecosystem);
            }

            if (drill?.Applies(canary.Ecosystem) == true)
            {
                b.AdditionalHandlers.Add(drill.CreateHandler());
            }
        }));
        return services.BuildServiceProvider();
    }

    private static async Task<IReadOnlyList<CheckResult>> CheckAsync(Canary canary, IEcosystemProvider provider, CancellationToken cancellationToken)
    {
        CheckResult Result(string check, Severity severity, string detail) => new(canary.Ecosystem, check, severity, detail);
        var results = new List<CheckResult>();
        var subject = $"{canary.Name} {canary.Version}";

        VersionFacts? facts;
        try
        {
            facts = (await provider.DescribeVersionsAsync(canary.Name, [canary.Version], cancellationToken)).GetValueOrDefault(canary.Version);
        }
        catch (Exception e)
        {
            return [Result("describe", Severity.Break, Failure(e)), Skipped(canary, "metadata"), Skipped(canary, "download")];
        }

        if (facts is null)
        {
            return [Result("describe", Severity.Break, $"Upstream no longer lists {subject}: a lost sheep, or a changed API."), Skipped(canary, "metadata"), Skipped(canary, "download")];
        }

        if (!facts.Integrity.Equals(canary.Pinned))
        {
            results.Add(Result("describe", Severity.Security, $"Upstream now publishes {facts.Integrity} for {subject}, which was approved at {canary.Pinned}. A published version must never change."));
        }
        else
        {
            results.Add(Result("describe", Severity.Pass, $"{subject} at {canary.Pinned}."));
        }

        var approved = new ApprovedVersion(canary.Version, canary.Pinned) { Files = facts.Files?.Text };
        results.Add(await MetadataAsync(canary, provider, approved, cancellationToken));
        results.Add(await DownloadAsync(canary, provider, approved, cancellationToken));
        return results;
    }

    private static CheckResult Skipped(Canary canary, string check) =>
        new(canary.Ecosystem, check, Severity.Break, "Not run: describe failed.");

    private static async Task<CheckResult> MetadataAsync(Canary canary, IEcosystemProvider provider, ApprovedVersion approved, CancellationToken cancellationToken)
    {
        const string Check = "metadata";
        try
        {
            var gate = new GatewayContext(new Uri($"https://flock.invalid/{canary.Ecosystem}/"), canary.Accept);
            var metadata = await provider.GetMetadataAsync(new MetadataRequest(canary.Name), [approved], gate, cancellationToken);
            if (metadata.IntegrityMismatches.Count > 0)
            {
                return new(canary.Ecosystem, Check, Severity.Security, $"Metadata hides {canary.Version}: its upstream hash no longer matches the approval.");
            }

            if (metadata.MissingUpstream.Count > 0)
            {
                return new(canary.Ecosystem, Check, Severity.Break, $"Metadata reports {canary.Version} missing upstream.");
            }

            return Encoding.UTF8.GetString(metadata.Content).Contains(canary.Version, StringComparison.Ordinal)
                ? new(canary.Ecosystem, Check, Severity.Pass, $"{canary.Version} is visible ({metadata.ContentType}).")
                : new(canary.Ecosystem, Check, Severity.Break, $"Filtered metadata ({metadata.ContentType}, {metadata.Content.Length} bytes) doesn't show the approved {canary.Version}.");
        }
        catch (Exception e)
        {
            return new(canary.Ecosystem, Check, Severity.Break, Failure(e));
        }
    }

    private static async Task<CheckResult> DownloadAsync(Canary canary, IEcosystemProvider provider, ApprovedVersion approved, CancellationToken cancellationToken)
    {
        const string Check = "download";
        try
        {
            UpstreamArtifact artifact;
            Integrity expected;
            if (canary.ContentPath is not null)
            {
                if (provider.Parse(canary.ContentPath) is not ContentRequest content)
                {
                    return new(canary.Ecosystem, Check, Severity.Break, $"The provider no longer reads {canary.ContentPath} as content.");
                }

                switch (await provider.OpenApprovedContentAsync(content, [approved], cancellationToken))
                {
                    case ApprovedContent served:
                        (artifact, expected) = (served.Artifact, served.Expected);
                        break;
                    case ContentRefused refused:
                        return new(canary.Ecosystem, Check, Severity.Break, $"Refused the approved content: {refused.Reason}");
                    default:
                        return new(canary.Ecosystem, Check, Severity.Break, "The provider gave no answer for the approved content.");
                }
            }
            else
            {
                var opened = await provider.OpenApprovedArtifactAsync(new ArtifactRequest(canary.Name, canary.Version, canary.Artifact), approved, cancellationToken);
                if (opened is null)
                {
                    return new(canary.Ecosystem, Check, Severity.Break, $"{canary.Artifact} is no longer one of {canary.Version}'s approved files.");
                }

                (artifact, expected) = (opened.Artifact, opened.Expected);
            }

            await using (artifact)
            {
                using var hasher = expected.CreateHasher();
                var buffer = new byte[81920];
                long length = 0;
                int read;
                while ((read = await artifact.Content.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    hasher.AppendData(buffer, 0, read);
                    length += read;
                }

                return expected.Matches(hasher.GetHashAndReset())
                    ? new(canary.Ecosystem, Check, Severity.Pass, $"{canary.Artifact}: {length} bytes, verified.")
                    : new(canary.Ecosystem, Check, Severity.Security, $"{canary.Artifact}: {length} bytes that don't match {expected}. The gate would refuse them.");
            }
        }
        catch (Exception e)
        {
            return new(canary.Ecosystem, Check, Severity.Break, Failure(e));
        }
    }

    private static string Failure(Exception e) => e switch
    {
        UpstreamException u => $"Upstream {u.Failure}: {u.Message}",
        OperationCanceledException => "Timed out.",
        _ => $"{e.GetType().Name}: {e.Message}",
    };
}
