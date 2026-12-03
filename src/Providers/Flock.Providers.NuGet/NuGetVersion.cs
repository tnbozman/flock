using System.Globalization;

namespace Flock.Providers.NuGet;

/// <summary>
/// NuGet versions as the v3 API addresses them: normalised (lower case, no build metadata, no
/// leading zeros, at least three parts, a fourth part only when it isn't zero) and ordered by
/// Semantic Versioning 2.0.
/// </summary>
internal static class NuGetVersion
{
    /// <summary>The normalised form, or null when <paramref name="version"/> isn't a NuGet version.</summary>
    public static string? TryNormalize(string? version)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Length > 128)
        {
            return null;
        }

        var text = version.Trim().ToLowerInvariant();
        var plus = text.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            text = text[..plus];
        }

        var dash = text.IndexOf('-', StringComparison.Ordinal);
        var release = dash >= 0 ? text[..dash] : text;
        var label = dash >= 0 ? text[(dash + 1)..] : null;
        var parts = release.Split('.');
        if (parts.Length is < 1 or > 4 || parts.Any(p => p.Length == 0 || !p.All(char.IsAsciiDigit) || p.Length > 9))
        {
            return null;
        }

        if (label is not null && (label.Length == 0 || label.Split('.').Any(l => l.Length == 0 || !l.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))))
        {
            return null;
        }

        var numbers = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToList();
        while (numbers.Count < 3)
        {
            numbers.Add(0);
        }

        if (numbers.Count == 4 && numbers[3] == 0)
        {
            numbers.RemoveAt(3);
        }

        var normalised = string.Join('.', numbers.Select(n => n.ToString(CultureInfo.InvariantCulture)));
        return label is null ? normalised : $"{normalised}-{label}";
    }

    public static string Normalize(string version) =>
        TryNormalize(version) ?? throw new FormatException($"'{version}' isn't a NuGet version.");

    /// <summary>Semantic Versioning 2.0 order. Versions that aren't valid sort first.</summary>
    public static int Compare(string? left, string? right)
    {
        var (a, b) = (TryNormalize(left), TryNormalize(right));
        if (a is null || b is null)
        {
            return (a is null ? 0 : 1) - (b is null ? 0 : 1);
        }

        var (aRelease, aLabel) = Split(a);
        var (bRelease, bLabel) = Split(b);
        for (var i = 0; i < 4; i++)
        {
            var c = (i < aRelease.Length ? aRelease[i] : 0).CompareTo(i < bRelease.Length ? bRelease[i] : 0);
            if (c != 0)
            {
                return c;
            }
        }

        if (aLabel is null || bLabel is null)
        {
            // A release sorts after its pre-releases.
            return (aLabel is null ? 1 : 0) - (bLabel is null ? 1 : 0);
        }

        var x = aLabel.Split('.');
        var y = bLabel.Split('.');
        for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            var xNumeric = int.TryParse(x[i], NumberStyles.None, CultureInfo.InvariantCulture, out var xn);
            var yNumeric = int.TryParse(y[i], NumberStyles.None, CultureInfo.InvariantCulture, out var yn);
            var c = (xNumeric, yNumeric) switch
            {
                (true, true) => xn.CompareTo(yn),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(x[i], y[i]),
            };
            if (c != 0)
            {
                return c;
            }
        }

        return x.Length.CompareTo(y.Length);
    }

    private static (int[] Release, string? Label) Split(string normalised)
    {
        var dash = normalised.IndexOf('-', StringComparison.Ordinal);
        var release = dash >= 0 ? normalised[..dash] : normalised;
        return (release.Split('.').Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray(), dash >= 0 ? normalised[(dash + 1)..] : null);
    }
}
