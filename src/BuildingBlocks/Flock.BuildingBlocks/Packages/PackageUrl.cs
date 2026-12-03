using System.Diagnostics.CodeAnalysis;

namespace Flock.BuildingBlocks.Packages;

/// <summary>
/// A package identity in package-URL form, for example <c>pkg:npm/%40scope/name@1.2.3</c>.
/// Only the parts flock needs are kept: type, namespace, name and version.
/// </summary>
public sealed record PackageUrl(string Type, string? Namespace, string Name, string? Version)
{
    public static bool TryParse(string? value, [NotNullWhen(true)] out PackageUrl? purl)
    {
        purl = null;
        if (string.IsNullOrWhiteSpace(value) || !value.StartsWith("pkg:", StringComparison.Ordinal))
        {
            return false;
        }

        var rest = value[4..];
        var cut = rest.IndexOfAny(['?', '#']);
        if (cut >= 0)
        {
            rest = rest[..cut];
        }

        string? version = null;
        var at = rest.LastIndexOf('@');
        var slash = rest.LastIndexOf('/');
        if (at > slash)
        {
            version = Uri.UnescapeDataString(rest[(at + 1)..]);
            rest = rest[..at];
            if (version.Length == 0)
            {
                return false;
            }
        }

        var parts = rest.Split('/');
        if (parts.Length < 2 || parts.Any(p => p.Length == 0))
        {
            return false;
        }

        var type = parts[0].ToLowerInvariant();
        var name = Uri.UnescapeDataString(parts[^1]);
        var ns = parts.Length > 2 ? Uri.UnescapeDataString(string.Join('/', parts[1..^1])) : null;
        purl = new PackageUrl(type, ns, name, version);
        return true;
    }

    /// <summary>
    /// Builds a package URL from a name as the ecosystem writes it, splitting off any namespace at
    /// the last slash (npm's <c>@scope/name</c>).
    /// </summary>
    public static PackageUrl Create(string ecosystem, string name, string? version)
    {
        ArgumentNullException.ThrowIfNull(ecosystem);
        ArgumentNullException.ThrowIfNull(name);
        var slash = name.LastIndexOf('/');
        return new PackageUrl(ecosystem.ToLowerInvariant(), slash > 0 ? name[..slash] : null, slash > 0 ? name[(slash + 1)..] : name, version);
    }

    /// <summary>Name including any namespace, as the ecosystem writes it (for npm, <c>@scope/name</c>).</summary>
    public string FullName => Namespace is null ? Name : $"{Namespace}/{Name}";

    public override string ToString()
    {
        var ns = Namespace is null ? string.Empty : Uri.EscapeDataString(Namespace).Replace("%2F", "/", StringComparison.Ordinal) + "/";
        var version = Version is null ? string.Empty : "@" + Uri.EscapeDataString(Version);
        return $"pkg:{Type}/{ns}{Uri.EscapeDataString(Name)}{version}";
    }
}
