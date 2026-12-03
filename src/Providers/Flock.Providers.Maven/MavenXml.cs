using System.Text;
using System.Xml;
using System.Xml.Linq;
using Flock.Providers.Sdk;

namespace Flock.Providers.Maven;

/// <summary>An artifact's <c>maven-metadata.xml</c>: the versions upstream lists, in its order.</summary>
internal sealed record MavenMetadata(IReadOnlyList<string> Versions, string? LastUpdated);

/// <summary>Reads and writes the XML Maven repositories serve, safely: no DTDs, no external entities.</summary>
internal static class MavenXml
{
    private static readonly XmlReaderSettings Safe = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        MaxCharactersInDocument = 16 * 1024 * 1024,
    };

    public static XDocument Load(byte[] content, string what)
    {
        try
        {
            using var stream = new MemoryStream(content);
            using var reader = XmlReader.Create(stream, Safe);
            return XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The repository's {what} isn't valid XML.", ex);
        }
    }

    public static MavenMetadata ReadMetadata(byte[] content, string what)
    {
        var root = Load(content, what).Root;
        if (root?.Name.LocalName != "metadata")
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The repository's {what} isn't Maven metadata.");
        }

        var versioning = Child(root, "versioning");
        var versions = Child(versioning, "versions")?.Elements().Where(e => e.Name.LocalName == "version").Select(e => e.Value.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.Ordinal).ToList() ?? [];
        return new MavenMetadata(versions, Child(versioning, "lastUpdated")?.Value.Trim());
    }

    /// <summary>The <c>packaging</c> a pom declares (not inherited from a parent), <c>jar</c> when it declares none.</summary>
    public static string Packaging(byte[] pom, string what)
    {
        var root = Load(pom, what).Root;
        if (root?.Name.LocalName != "project")
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The repository's {what} isn't a Maven pom.");
        }

        var packaging = Child(root, "packaging")?.Value.Trim();
        return string.IsNullOrEmpty(packaging) ? "jar" : packaging;
    }

    /// <summary>Writes the flock's view of an artifact's metadata: only the versions it serves.</summary>
    public static byte[] WriteMetadata(MavenCoordinates coordinates, IReadOnlyList<string> versions, string? lastUpdated)
    {
        var versioning = new XElement("versioning");
        if (versions.Max(MavenVersion.Instance) is { } latest)
        {
            versioning.Add(new XElement("latest", latest), new XElement("release", latest));
        }

        versioning.Add(new XElement("versions", versions.Select(v => new XElement("version", v))));
        if (lastUpdated is not null)
        {
            versioning.Add(new XElement("lastUpdated", lastUpdated));
        }

        var document = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement("metadata",
                new XElement("groupId", coordinates.Group),
                new XElement("artifactId", coordinates.Artifact),
                versioning));
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
        {
            document.Save(writer);
        }

        return stream.ToArray();
    }

    private static XElement? Child(XElement? parent, string name) =>
        parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);
}
