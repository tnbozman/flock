using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using Flock.Modules.Gateway.Contracts;
using Flock.Providers.Sdk;

namespace Flock.Modules.Gateway.Services;

/// <summary>Settings under <c>Gateway:Compare</c>: how much of a package flock reads to compare two versions.</summary>
public sealed class CompareOptions
{
    public const string Section = "Gateway:Compare";

    /// <summary>The largest archive read, as downloaded (default 64 MB).</summary>
    public long MaxArchiveBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>The most files one archive may hold (default 20,000).</summary>
    public int MaxFiles { get; set; } = 20_000;

    /// <summary>The most bytes one archive may unpack to, which stops zip bombs (default 512 MB).</summary>
    public long MaxUnpackedBytes { get; set; } = 512L * 1024 * 1024;

    /// <summary>Files larger than this are hashed but not scanned (default 4 MB).</summary>
    public int MaxScannedFileBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>How long one comparison may take (default 1 minute).</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>How many comparisons one replica runs at once; the rest wait their turn (default 2).</summary>
    public int MaxConcurrent { get; set; } = 2;
}

/// <summary>One file in an archive: its path (with the version written as <c>{version}</c>), size, hash and what it does.</summary>
internal sealed record ArchiveFile(string Path, long Size, string Sha256, IReadOnlySet<Indicator> Indicators);

/// <summary>An archive, read: its files by path, and what was verified.</summary>
internal sealed record ArchiveContents(string FileName, string Integrity, IReadOnlyDictionary<string, ArchiveFile> Files, long Bytes);

/// <summary>Why an archive couldn't be read, with the stable error code to answer.</summary>
internal sealed class ArchiveException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Reads a package archive in memory: downloads it (up to a limit), verifies every byte against the expected hash
/// before opening it, then walks its files, hashing and scanning each. Nothing is written to disk or kept: the bytes
/// are dropped when this returns, and only paths, sizes, hashes and indicators leave.
/// </summary>
internal static class ArchiveReader
{
    public static async Task<ArchiveContents> ReadAsync(string ecosystem, string version, PackageArchive archive, CompareOptions limits, CancellationToken cancellationToken)
    {
        byte[] bytes;
        await using (archive.Artifact)
        {
            if (archive.Artifact.Length > limits.MaxArchiveBytes)
            {
                throw TooLarge(archive.FileName, limits);
            }

            bytes = await DownloadVerifiedAsync(archive, limits, cancellationToken);
        }

        var entries = archive.Format switch
        {
            ArchiveFormat.TarGzip => ReadTar(bytes, archive.FileName, limits),
            ArchiveFormat.Zip => ReadZip(bytes, archive.FileName, limits),
            _ => throw new ArchiveException(GatewayErrors.InvalidArchive, $"flock doesn't read {archive.Format} archives."),
        };

        var paths = StripCommonFolder(entries.Select(e => e.Path).ToList());
        var files = new Dictionary<string, ArchiveFile>(StringComparer.Ordinal);
        long total = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            var (_, content) = entries[i];
            var path = Generalise(paths[i], version);
            if (path.Length == 0)
            {
                continue;
            }

            total += content.Length;
            var indicators = content.Length <= limits.MaxScannedFileBytes
                ? ContentScanner.Scan(ecosystem, path, content)
                : new HashSet<Indicator>();
            files[path] = new ArchiveFile(path, content.Length, Convert.ToHexStringLower(SHA256.HashData(content)), indicators);
        }

        return new ArchiveContents(archive.FileName, archive.Expected.ToString(), files, total);
    }

    private static async Task<byte[]> DownloadVerifiedAsync(PackageArchive archive, CompareOptions limits, CancellationToken cancellationToken)
    {
        using var hasher = archive.Expected.CreateHasher();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await archive.Artifact.Content.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limits.MaxArchiveBytes)
            {
                throw TooLarge(archive.FileName, limits);
            }

            hasher.AppendData(chunk, 0, read);
            buffer.Write(chunk, 0, read);
        }

        // Verified before a single entry is opened: unverified bytes are never parsed.
        if (!archive.Expected.Matches(hasher.GetHashAndReset()))
        {
            throw new ArchiveException(GatewayErrors.ArchiveMismatch, $"{archive.FileName} didn't match its hash ({archive.Expected.Algorithm}); nothing was compared.");
        }

        return buffer.ToArray();
    }

    private static List<(string Path, byte[] Content)> ReadTar(byte[] bytes, string fileName, CompareOptions limits)
    {
        var entries = new List<(string, byte[])>();
        long unpacked = 0;
        try
        {
            using var gzip = new GZipStream(new MemoryStream(bytes, writable: false), CompressionMode.Decompress);
            using var tar = new TarReader(gzip);
            while (tar.GetNextEntry() is { } entry)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile))
                {
                    continue;
                }

                var content = ReadCapped(entry.DataStream, fileName, limits, ref unpacked);
                Add(entries, entry.Name, content, fileName, limits);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or EndOfStreamException or ArgumentException)
        {
            throw new ArchiveException(GatewayErrors.InvalidArchive, $"{fileName} isn't a gzipped tar flock can read.");
        }

        return entries;
    }

    private static List<(string Path, byte[] Content)> ReadZip(byte[] bytes, string fileName, CompareOptions limits)
    {
        var entries = new List<(string, byte[])>();
        long unpacked = 0;
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
            if (zip.Entries.Count > limits.MaxFiles)
            {
                throw TooMany(fileName, limits);
            }

            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    continue;
                }

                using var stream = entry.Open();
                var content = ReadCapped(stream, fileName, limits, ref unpacked);
                Add(entries, entry.FullName, content, fileName, limits);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or EndOfStreamException or ArgumentException)
        {
            throw new ArchiveException(GatewayErrors.InvalidArchive, $"{fileName} isn't a zip flock can read.");
        }

        return entries;
    }

    private static void Add(List<(string, byte[])> entries, string name, byte[] content, string fileName, CompareOptions limits)
    {
        if (entries.Count >= limits.MaxFiles)
        {
            throw TooMany(fileName, limits);
        }

        entries.Add((Clean(name), content));
    }

    /// <summary>Reads one entry, counting what it unpacks to against the archive's limit, whatever its header claims.</summary>
    private static byte[] ReadCapped(Stream? stream, string fileName, CompareOptions limits, ref long unpacked)
    {
        if (stream is null)
        {
            return [];
        }

        using var content = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            unpacked += read;
            if (unpacked > limits.MaxUnpackedBytes)
            {
                throw new ArchiveException(GatewayErrors.ArchiveTooLarge,
                    $"{fileName} unpacks to more than {limits.MaxUnpackedBytes / (1024 * 1024)} MB, more than flock reads to compare.");
            }

            content.Write(chunk, 0, read);
        }

        return content.ToArray();
    }

    /// <summary>A path as flock shows it: forward slashes, no leading <c>./</c> or <c>/</c>, no control characters, at most 300 characters.</summary>
    internal static string Clean(string name)
    {
        var path = new string([.. name.Replace('\\', '/').Where(c => !char.IsControl(c))]);
        while (path.StartsWith("./", StringComparison.Ordinal) || path.StartsWith('/'))
        {
            path = path.StartsWith('/') ? path[1..] : path[2..];
        }

        return path.Length <= 300 ? path : path[..297] + "...";
    }

    /// <summary>
    /// Drops the one folder every file sits in (npm's <c>package/</c>, an sdist's <c>name-1.0/</c>), so the same file
    /// has the same path in both versions.
    /// </summary>
    internal static List<string> StripCommonFolder(List<string> paths)
    {
        if (paths.Count == 0 || paths.Any(p => !p.Contains('/', StringComparison.Ordinal)))
        {
            return paths;
        }

        var first = paths[0][..(paths[0].IndexOf('/', StringComparison.Ordinal) + 1)];
        return paths.All(p => p.StartsWith(first, StringComparison.Ordinal)) ? [.. paths.Select(p => p[first.Length..])] : paths;
    }

    /// <summary>Writes the version as <c>{version}</c>, so <c>six-1.16.0.dist-info/METADATA</c> matches <c>six-1.17.0.dist-info/METADATA</c>.</summary>
    internal static string Generalise(string path, string version) =>
        version.Length == 0 ? path : path.Replace(version, "{version}", StringComparison.Ordinal);

    private static ArchiveException TooLarge(string fileName, CompareOptions limits) =>
        new(GatewayErrors.ArchiveTooLarge, $"{fileName} is larger than {limits.MaxArchiveBytes / (1024 * 1024)} MB, more than flock reads to compare.");

    private static ArchiveException TooMany(string fileName, CompareOptions limits) =>
        new(GatewayErrors.ArchiveTooLarge, $"{fileName} holds more than {limits.MaxFiles:N0} files, more than flock reads to compare.");
}
