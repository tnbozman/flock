using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Flock.Providers.Sdk;

namespace Flock.Providers.Oci;

/// <summary>
/// Image names and references as flock writes them. A name always starts with the registry it comes
/// from, such as <c>docker.io/library/alpine</c> or <c>ghcr.io/acme/api</c>, so one flock can govern
/// images from several registries and an approval never means "whichever registry answers first".
/// A version is always a digest, such as <c>sha256:...</c>: tags move, digests don't.
/// </summary>
internal static partial class OciNames
{
    /// <summary>The OCI distribution spec's repository name grammar (lower case, separators inside components).</summary>
    [GeneratedRegex("^[a-z0-9]+(?:(?:[._]|__|-+)[a-z0-9]+)*(?:/[a-z0-9]+(?:(?:[._]|__|-+)[a-z0-9]+)*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryPattern();

    [GeneratedRegex("^(?:sha256:[a-f0-9]{64}|sha512:[a-f0-9]{128})$", RegexOptions.CultureInvariant)]
    private static partial Regex DigestPattern();

    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();

    public static bool IsDigest(string? reference) => reference is not null && DigestPattern().IsMatch(reference);

    public static bool IsTag(string? reference) => reference is not null && TagPattern().IsMatch(reference);

    /// <summary>The hash a digest names, in the form flock records at approval.</summary>
    public static Integrity Integrity(string digest)
    {
        if (!IsDigest(digest))
        {
            throw new FormatException($"'{digest}' isn't a sha256 or sha512 digest.");
        }

        var colon = digest.IndexOf(':', StringComparison.Ordinal);
        return Sdk.Integrity.FromDigest(digest[..colon], Convert.FromHexString(digest[(colon + 1)..]));
    }

    /// <summary>The digest an integrity names, such as <c>sha256:...</c>.</summary>
    public static string Digest(Integrity integrity) =>
        $"{integrity.Algorithm}:{Convert.ToHexStringLower(integrity.Digest.Span)}";

    /// <summary>
    /// Splits a name into the registry it comes from and the repository there. Docker Hub's official
    /// images get their <c>library/</c> prefix, as the Docker CLI adds it.
    /// </summary>
    public static bool TryParse(string name, IReadOnlyDictionary<string, OciRegistry> registries, [NotNullWhen(true)] out ImageName? image)
    {
        image = null;
        var slash = name.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0)
        {
            return false;
        }

        var host = name[..slash].ToLowerInvariant();
        var repository = name[(slash + 1)..];
        if (!registries.ContainsKey(host) || !RepositoryPattern().IsMatch(repository))
        {
            return false;
        }

        if (host == "docker.io" && !repository.Contains('/', StringComparison.Ordinal))
        {
            repository = "library/" + repository;
        }

        image = new ImageName(host, repository);
        return true;
    }
}

/// <summary>An image name: the registry (as flock knows it) and the repository there.</summary>
internal sealed record ImageName(string Registry, string Repository)
{
    public override string ToString() => $"{Registry}/{Repository}";
}
