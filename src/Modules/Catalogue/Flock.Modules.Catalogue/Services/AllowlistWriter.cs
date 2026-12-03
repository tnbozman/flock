using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Flock.BuildingBlocks.Packages;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;

namespace Flock.Modules.Catalogue.Services;

/// <summary>One file in the allowlist mirror.</summary>
public sealed record MirrorFile(string Path, string Content);

/// <summary>
/// Renders a package's versions as the YAML file flock writes to the allowlist mirror
/// (<c>&lt;ecosystem&gt;/&lt;name&gt;.yaml</c>). Every scalar is a JSON-escaped double-quoted
/// string, which YAML reads as written, so free text can't change the file's structure.
/// </summary>
public static class AllowlistWriter
{
    private static readonly JsonSerializerOptions Quoting = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static MirrorFile Render(string ecosystem, string name, IEnumerable<PackageVersionRecord> versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        return new MirrorFile(PathFor(ecosystem, name), Content(name, versions));
    }

    public static string PathFor(string ecosystem, string name)
    {
        var parts = $"{ecosystem}/{name}".Split('/');
        if (string.IsNullOrWhiteSpace(name) || parts.Any(p => p.Length == 0 || p is "." or ".." || p.Contains('\\', StringComparison.Ordinal)))
        {
            throw new ArgumentException($"'{ecosystem}/{name}' can't be a path in the mirror.", nameof(name));
        }

        return string.Join('/', parts) + ".yaml";
    }

    private static string Content(string name, IEnumerable<PackageVersionRecord> versions)
    {
        var yaml = new StringBuilder()
            .Append("# Written by flock. A read-only mirror for audit: decisions are made in flock, not here.\n")
            .Append(CultureInfo.InvariantCulture, $"name: {Quote(name)}\n")
            .Append("versions:\n");
        foreach (var v in versions.OrderByDescending(v => v.Version, VersionOrder.Instance))
        {
            yaml.Append(CultureInfo.InvariantCulture, $"  - version: {Quote(v.Version)}\n");
            yaml.Append(CultureInfo.InvariantCulture, $"    state: {State(v.State)}\n");
            Optional(yaml, "hash", v.Integrity);
            Optional(yaml, "decided_by", v.DecidedByName);
            Optional(yaml, "decided_by_id", v.DecidedById);
            Optional(yaml, "decided_at", v.UpdatedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            Optional(yaml, "request", v.RequestId?.ToString());
            Optional(yaml, "reason", v.Reason);
            Optional(yaml, "alternative", v.Alternative);
            Optional(yaml, "risk_accepted_until", v.RiskAcceptedUntil?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
        }

        return yaml.ToString();
    }

    private static void Optional(StringBuilder yaml, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            yaml.Append(CultureInfo.InvariantCulture, $"    {key}: {Quote(value)}\n");
        }
    }

    private static string Quote(string value) => JsonSerializer.Serialize(value, Quoting);

    private static string State(PackageState state) => state switch
    {
        PackageState.Approved => "approved",
        PackageState.Quarantined => "quarantined",
        PackageState.MissingUpstream => "missing_upstream",
        PackageState.Rejected => "rejected",
        _ => "unknown",
    };
}
