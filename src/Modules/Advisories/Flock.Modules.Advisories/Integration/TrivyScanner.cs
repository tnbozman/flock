using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Modules.Advisories.Contracts;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Advisories.Integration;

/// <summary>Runs the Trivy command. A seam, so tests never start a process.</summary>
public interface ITrivyRunner
{
    /// <summary>Runs <c>trivy</c> with these arguments and returns its exit code, standard output and standard error.</summary>
    Task<(int ExitCode, string Output, string Error)> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

internal sealed class TrivyProcessRunner(IOptions<AdvisoriesOptions> options) : ITrivyRunner
{
    public async Task<(int ExitCode, string Output, string Error)> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(options.Value.Trivy.Command)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Trivy didn't start.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }
}

/// <summary>
/// Scans container images with Trivy (https://trivy.dev): the OS packages and language libraries in an
/// image's layers, against Trivy's vulnerability database. Trivy reads the image straight from its
/// registry by digest, keeps its layers in memory only, and flock keeps nothing but the findings.
/// A scan that fails, times out or can't be read fails closed.
/// </summary>
internal sealed class TrivyScanner(ITrivyRunner runner, IHttpClientFactory clients, IOptions<AdvisoriesOptions> options)
{
    public const string HttpClientName = "flock-advisories-trivy";

    public async Task<IReadOnlyDictionary<AdvisoryQuery, IReadOnlyList<Vulnerability>>> QueryAsync(IReadOnlyList<AdvisoryQuery> versions, CancellationToken cancellationToken)
    {
        var found = new ConcurrentDictionary<AdvisoryQuery, IReadOnlyList<Vulnerability>>();
        await Parallel.ForEachAsync(
            versions.Distinct(),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Value.Trivy.Concurrency), CancellationToken = cancellationToken },
            async (version, token) => found[version] = Read(await ReportAsync(version, token), $"{version.Name}@{version.Version}"));
        return found;
    }

    private async Task<JsonObject> ReportAsync(AdvisoryQuery version, CancellationToken cancellationToken)
    {
        var image = $"{version.Name}@{version.Version}";
        if (!version.Version.StartsWith("sha256:", StringComparison.Ordinal) && !version.Version.StartsWith("sha512:", StringComparison.Ordinal))
        {
            throw new AdvisorySourceException($"{image} isn't pinned by digest, so it can't be scanned.");
        }

        var trivy = options.Value.Trivy;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(trivy.Timeout);
        try
        {
            return trivy.ReportServer is { } server ? await FetchAsync(server, image, timeout.Token) : await RunAsync(image, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AdvisorySourceException($"Trivy took longer than {trivy.Timeout} to scan {image}.");
        }
    }

    private async Task<JsonObject> RunAsync(string image, CancellationToken cancellationToken)
    {
        List<string> arguments =
        [
            "image", "--format", "json", "--quiet", "--scanners", "vuln",
            "--image-src", "remote", "--cache-backend", "memory", "--timeout", $"{(int)options.Value.Trivy.Timeout.TotalSeconds}s",
        ];
        if (options.Value.Trivy.Server is { } server)
        {
            arguments.AddRange(["--server", server.AbsoluteUri.TrimEnd('/')]);
        }

        arguments.Add(image);
        (int ExitCode, string Output, string Error) result;
        try
        {
            result = await runner.RunAsync(arguments, cancellationToken);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new AdvisorySourceException($"Trivy couldn't be run ('{options.Value.Trivy.Command}'), so images can't be scanned. Install it or set Advisories:Trivy.", ex);
        }

        if (result.ExitCode != 0)
        {
            var why = result.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? $"exit code {result.ExitCode}";
            throw new AdvisorySourceException($"Trivy couldn't scan {image}: {(why.Length > 300 ? why[..297] + "..." : why)}");
        }

        return Parse(result.Output, image);
    }

    private async Task<JsonObject> FetchAsync(Uri server, string image, CancellationToken cancellationToken)
    {
        var uri = new Uri(server.AbsoluteUri.TrimEnd('/') + "/" + image);
        try
        {
            using var response = await clients.CreateClient(HttpClientName).GetAsync(uri, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new AdvisorySourceException($"The Trivy report server answered {(int)response.StatusCode} for {image}.");
            }

            return Parse(await response.Content.ReadAsStringAsync(cancellationToken), image);
        }
        catch (HttpRequestException ex)
        {
            throw new AdvisorySourceException($"The Trivy report server didn't answer for {image}.", ex);
        }
    }

    private static JsonObject Parse(string json, string image)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? throw new AdvisorySourceException($"Trivy's report for {image} isn't a JSON object.");
        }
        catch (JsonException ex)
        {
            throw new AdvisorySourceException($"Trivy's report for {image} isn't valid JSON.", ex);
        }
    }

    /// <summary>
    /// Reads a Trivy JSON report (schema 2) into one advisory per vulnerability id, listing every package
    /// in the image it affects. Severity is Trivy's own rating.
    /// </summary>
    internal static IReadOnlyList<Vulnerability> Read(JsonObject report, string image)
    {
        if (report["SchemaVersion"] is not JsonValue schema || !schema.TryGetValue<int>(out var version) || version != 2)
        {
            throw new AdvisorySourceException($"Trivy's report for {image} isn't schema version 2.");
        }

        var findings = (report["Results"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .SelectMany(result => (result["Vulnerabilities"] as JsonArray ?? []).OfType<JsonObject>().Select(v => (Result: result, Finding: v)))
            .Where(f => Text(f.Finding["VulnerabilityID"]) is not null);

        return [.. findings
            .GroupBy(f => Text(f.Finding["VulnerabilityID"])!, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var first = g.First().Finding;
                var components = g
                    .Select(f => new AffectedComponent(
                        Text(f.Finding["PkgName"]) ?? "unknown",
                        Text(f.Finding["InstalledVersion"]) ?? "unknown",
                        Text(f.Finding["FixedVersion"]),
                        Text(f.Result["Type"]) ?? "unknown"))
                    .Distinct()
                    .ToList();
                var fixedIn = components
                    .SelectMany(c => (c.FixedVersion ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                var aliases = (first["VendorIDs"] as JsonArray ?? []).Select(Text).OfType<string>().Where(a => a != g.Key).Distinct(StringComparer.Ordinal).ToList();
                var summary = Text(first["Title"]) ?? Text(first["Description"])?.Split('\n', 2)[0] ?? g.Key;
                return new Vulnerability(
                    g.Key,
                    aliases,
                    summary.Length > 300 ? summary[..297] + "..." : summary,
                    g.Select(f => Rating(Text(f.Finding["Severity"]))).Max(),
                    fixedIn)
                {
                    Url = Text(first["PrimaryURL"]),
                    Components = components,
                };
            })];
    }

    private static AdvisorySeverity Rating(string? value) => value?.ToUpperInvariant() switch
    {
        "LOW" => AdvisorySeverity.Low,
        "MEDIUM" or "MODERATE" => AdvisorySeverity.Moderate,
        "HIGH" => AdvisorySeverity.High,
        "CRITICAL" => AdvisorySeverity.Critical,
        _ => AdvisorySeverity.Unknown,
    };

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}

/// <summary>
/// Which advisories affect package versions, from the right source for each ecosystem: Trivy for
/// container images, OSV for everything else.
/// </summary>
internal sealed class VulnerabilitySources(OsvDatabase osv, TrivyScanner trivy) : IVulnerabilityDatabase
{
    public const string Images = "oci";

    public Task<IReadOnlyDictionary<AdvisoryQuery, IReadOnlyList<Vulnerability>>> QueryAsync(
        string ecosystem, IReadOnlyList<AdvisoryQuery> versions, CancellationToken cancellationToken) =>
        string.Equals(ecosystem, Images, StringComparison.OrdinalIgnoreCase)
            ? trivy.QueryAsync(versions, cancellationToken)
            : osv.QueryAsync(ecosystem, versions, cancellationToken);
}
