using System.Text.Json;
using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Assurance.Contracts;

namespace Flock.Modules.Assurance.Services;

/// <summary>What flock keeps of an SBOM: its digest, the version it names, and its components' package URLs.</summary>
/// <param name="Sha256">SHA-256 of the SBOM as sent.</param>
/// <param name="Version">The version of the application it describes (<c>metadata.component.version</c>), if given.</param>
/// <param name="Components">Each component with a package URL, once, without qualifiers.</param>
/// <param name="Unidentified">Components with no package URL, which flock can't check.</param>
public sealed record ParsedSbom(string Sha256, string? Version, IReadOnlyList<PackageUrl> Components, int Unidentified);

/// <summary>
/// Reads a CycloneDX JSON SBOM (spec 1.4 to 1.6), as Syft, cdxgen, Trivy and the CycloneDX tools write it.
/// Only package URLs are kept; names, licences, hashes and anything else stay with the build.
/// </summary>
public static class SbomReader
{
    private static readonly string[] SpecVersions = ["1.4", "1.5", "1.6"];

    public static Result<ParsedSbom> Read(string json, int maxComponents)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 256 });
        }
        catch (JsonException)
        {
            return Invalid("The SBOM isn't JSON. Send a CycloneDX JSON SBOM (spec 1.4 to 1.6).");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "bomFormat") != "CycloneDX")
            {
                return Invalid("The SBOM isn't CycloneDX: bomFormat must be \"CycloneDX\". SPDX isn't read yet.");
            }

            if (Text(root, "specVersion") is not { } spec || !SpecVersions.Contains(spec))
            {
                return Invalid($"CycloneDX spec {Text(root, "specVersion") ?? "(none)"} isn't read: send 1.4, 1.5 or 1.6.");
            }

            var self = root.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object
                && metadata.TryGetProperty("component", out var component) && component.ValueKind == JsonValueKind.Object
                ? component
                : (JsonElement?)null;

            var purls = new SortedDictionary<string, PackageUrl>(StringComparer.Ordinal);
            var unidentified = 0;
            var seen = 0;
            var stack = new Stack<JsonElement>();
            if (root.TryGetProperty("components", out var top) && top.ValueKind == JsonValueKind.Array)
            {
                stack.Push(top);
            }

            while (stack.Count > 0)
            {
                foreach (var item in stack.Pop().EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (++seen > maxComponents)
                    {
                        return Invalid($"The SBOM lists more than {maxComponents} components.");
                    }

                    if (PackageUrl.TryParse(Text(item, "purl"), out var purl) && purl.Version is not null)
                    {
                        var plain = purl with { Type = purl.Type.ToLowerInvariant() };
                        purls.TryAdd(plain.ToString(), plain);
                    }
                    else if (Text(item, "type") is not ("file" or "data" or "machine-learning-model"))
                    {
                        unidentified++;
                    }

                    if (item.TryGetProperty("components", out var nested) && nested.ValueKind == JsonValueKind.Array)
                    {
                        stack.Push(nested);
                    }
                }
            }

            if (purls.Count == 0)
            {
                return Invalid("No component has a package URL with a version (purl), so flock can't check anything. Generate the SBOM from the lockfile or the built image.");
            }

            return new ParsedSbom(Canonical.Sha256(json), self is { } s ? Text(s, "version") : null, [.. purls.Values], unidentified);
        }
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static Error Invalid(string message) => new(AssuranceErrors.SbomInvalid, message);
}
