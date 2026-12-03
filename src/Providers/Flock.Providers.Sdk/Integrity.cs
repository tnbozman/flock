using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace Flock.Providers.Sdk;

/// <summary>
/// A content hash in Subresource Integrity form, such as <c>sha512-XI5M...EA==</c>. This is the
/// form flock records at approval, whatever the ecosystem writes natively.
/// </summary>
public sealed record Integrity
{
    private static readonly Dictionary<string, (HashAlgorithmName Name, int Bytes)> Algorithms = new(StringComparer.Ordinal)
    {
        ["sha256"] = (HashAlgorithmName.SHA256, 32),
        ["sha384"] = (HashAlgorithmName.SHA384, 48),
        ["sha512"] = (HashAlgorithmName.SHA512, 64),
    };

    private readonly byte[] _digest;

    private Integrity(string algorithm, byte[] digest)
    {
        Algorithm = algorithm;
        _digest = digest;
    }

    /// <summary><c>sha256</c>, <c>sha384</c> or <c>sha512</c>. Weaker hashes are never accepted.</summary>
    public string Algorithm { get; }

    public ReadOnlyMemory<byte> Digest => _digest;

    public static Integrity Parse(string value) =>
        TryParse(value, out var integrity) ? integrity : throw new FormatException($"'{value}' isn't a sha256, sha384 or sha512 integrity value.");

    public static bool TryParse(string? value, [NotNullWhen(true)] out Integrity? integrity)
    {
        integrity = null;
        var dash = value?.IndexOf('-', StringComparison.Ordinal) ?? -1;
        if (value is null || dash <= 0 || !Algorithms.TryGetValue(value[..dash], out var algorithm))
        {
            return false;
        }

        var options = value[(dash + 1)..];
        var question = options.IndexOf('?', StringComparison.Ordinal);
        var base64 = question >= 0 ? options[..question] : options;
        var buffer = new byte[algorithm.Bytes];
        if (!Convert.TryFromBase64String(base64, buffer, out var written) || written != algorithm.Bytes)
        {
            return false;
        }

        integrity = new Integrity(value[..dash], buffer);
        return true;
    }

    /// <summary>
    /// The strongest hash in an SRI string that may list several, such as npm's
    /// <c>dist.integrity</c>. Null when there's none flock accepts.
    /// </summary>
    public static Integrity? Strongest(string? values) =>
        values?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(v => TryParse(v, out var i) ? i : null)
            .OfType<Integrity>()
            .MaxBy(i => i.Digest.Length);

    /// <summary>Builds the integrity of content already hashed with <paramref name="algorithm"/>.</summary>
    public static Integrity FromDigest(string algorithm, byte[] digest) =>
        Algorithms.TryGetValue(algorithm, out var a) && digest.Length == a.Bytes
            ? new Integrity(algorithm, [.. digest])
            : throw new ArgumentException($"A {algorithm} digest must be {(Algorithms.TryGetValue(algorithm, out var b) ? b.Bytes : 0)} bytes.", nameof(digest));

    /// <summary>An incremental hasher for this integrity's algorithm.</summary>
    public IncrementalHash CreateHasher() => IncrementalHash.CreateHash(Algorithms[Algorithm].Name);

    /// <summary>Constant-time comparison with a computed digest.</summary>
    public bool Matches(ReadOnlySpan<byte> digest) =>
        CryptographicOperations.FixedTimeEquals(digest, _digest);

    public bool Equals(Integrity? other) =>
        other is not null && Algorithm == other.Algorithm && other.Matches(_digest);

    public override int GetHashCode() => HashCode.Combine(Algorithm, Convert.ToBase64String(_digest));

    public override string ToString() => $"{Algorithm}-{Convert.ToBase64String(_digest)}";
}
