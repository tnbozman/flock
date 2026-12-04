using System.Text.Json.Nodes;

namespace Flock.Modules.Assurance.Services;

/// <summary>
/// The check catalogue (<c>flock.evidence.catalogue/v1</c>): every check flock publishes, what it proves, and what it
/// leaves for a person. It names no framework, so it fits any GRC platform: a collector maps each check to its
/// platform's requirements as partial coverage.
/// </summary>
public static class CheckCatalogue
{
    public const string ResourceName = "evidence-catalogue-v1.json";

    private static readonly Lazy<string> Text = new(() =>
    {
        using var stream = typeof(CheckCatalogue).Assembly.GetManifestResourceStream(ResourceName)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <summary>The catalogue as served.</summary>
    public static string Json => Text.Value;

    /// <summary>A fresh copy of the catalogue to read.</summary>
    public static JsonObject Document() => JsonNode.Parse(Text.Value)!.AsObject();
}
