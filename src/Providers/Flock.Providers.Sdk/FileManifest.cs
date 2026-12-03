using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Flock.Providers.Sdk;

/// <summary>
/// One file of a version that is several files, and the hashes flock computed from its bytes when the
/// version was described for approval.
/// </summary>
/// <param name="Name">The file name, such as <c>slf4j-api-2.0.9.jar</c>.</param>
/// <param name="Sha256">Its sha256, lower-case hex. Downloads are verified against this.</param>
/// <param name="Sha1">
/// Its sha1, lower-case hex, kept only so the gate can answer the checksum files older clients ask for
/// (Maven's <c>.sha1</c>). It is never used to verify anything.
/// </param>
public sealed record ManifestFile(string Name, string Sha256, string Sha1);

/// <summary>
/// The files flock approved for a version whose registry publishes no strong hash per version, such as a
/// Maven artifact (a pom, a jar, perhaps a Gradle module and other files, often with only sha1 checksums
/// upstream). flock hashes each file itself and approves the version at the sha256 of this manifest's
/// <see cref="Text"/>, so the manifest kept beside the approval can't be changed without the approval
/// no longer matching it. Each download is then verified against its own file's sha256.
/// </summary>
public sealed class FileManifest
{
    private readonly Dictionary<string, ManifestFile> _files;

    private FileManifest(IEnumerable<ManifestFile> files)
    {
        _files = files.ToDictionary(f => f.Name, StringComparer.Ordinal);
        Text = string.Concat(_files.Values
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .Select(f => $"{f.Name} sha256:{f.Sha256} sha1:{f.Sha1}\n"));
        Digest = Integrity.FromDigest("sha256", SHA256.HashData(Encoding.UTF8.GetBytes(Text)));
    }

    /// <summary>The files, by name.</summary>
    public IReadOnlyDictionary<string, ManifestFile> Files => _files;

    /// <summary>The canonical form flock stores: one line per file, sorted by name.</summary>
    public string Text { get; }

    /// <summary>The sha256 of <see cref="Text"/>: the hash the version is approved at.</summary>
    public Integrity Digest { get; }

    /// <summary>A manifest of <paramref name="files"/>.</summary>
    /// <exception cref="ArgumentException">There are no files, a name repeats, or a name or hash isn't valid.</exception>
    public static FileManifest Create(IEnumerable<ManifestFile> files)
    {
        var list = files.ToList();
        if (list.Count == 0)
        {
            throw new ArgumentException("A manifest needs at least one file.", nameof(files));
        }

        foreach (var file in list)
        {
            if (!IsName(file.Name) || !IsHex(file.Sha256, 64) || !IsHex(file.Sha1, 40))
            {
                throw new ArgumentException($"'{file.Name}' isn't a file name with a lower-case sha256 and sha1.", nameof(files));
            }
        }

        if (list.Select(f => f.Name).Distinct(StringComparer.Ordinal).Count() != list.Count)
        {
            throw new ArgumentException("A file is listed twice.", nameof(files));
        }

        return new FileManifest(list);
    }

    /// <summary>
    /// Reads a stored manifest, but only if it hashes to <paramref name="approved"/>. A manifest that is
    /// missing, malformed or doesn't match the approval is no approval at all: false.
    /// </summary>
    public static bool TryRead(string? text, Integrity approved, [NotNullWhen(true)] out FileManifest? manifest)
    {
        ArgumentNullException.ThrowIfNull(approved);
        manifest = null;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var files = new List<ManifestFile>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ');
            if (parts.Length != 3 || !parts[1].StartsWith("sha256:", StringComparison.Ordinal) || !parts[2].StartsWith("sha1:", StringComparison.Ordinal))
            {
                return false;
            }

            files.Add(new ManifestFile(parts[0], parts[1]["sha256:".Length..], parts[2]["sha1:".Length..]));
        }

        try
        {
            var read = Create(files);
            if (!read.Digest.Equals(approved))
            {
                return false;
            }

            manifest = read;
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The sha256 a file's bytes must match, as an integrity value, or null when it isn't one of the files.</summary>
    public Integrity? ExpectedFor(string name) =>
        _files.TryGetValue(name, out var file) ? Integrity.FromDigest("sha256", Convert.FromHexString(file.Sha256)) : null;

    private static bool IsName(string name) =>
        name.Length is > 0 and <= 255 && name is not ("." or "..") && name.All(c => c > ' ' && c < 127 && c is not ('/' or '\\'));

    private static bool IsHex(string text, int length) =>
        text.Length == length && text.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{_files.Count} files at {Digest}");
}
