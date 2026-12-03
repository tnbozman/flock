using System.Globalization;

namespace Flock.BuildingBlocks.Packages;

/// <summary>
/// Orders version strings the way most ecosystems do: dot-separated numbers compared as numbers,
/// and a pre-release (<c>-rc.1</c>) before its release. Good enough to say which versions are newer;
/// providers own exact precedence rules for their ecosystem.
/// </summary>
public sealed class VersionOrder : IComparer<string>
{
    public static readonly VersionOrder Instance = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null || y is null)
        {
            return x is null ? -1 : 1;
        }

        var (xCore, xPre) = Split(x);
        var (yCore, yPre) = Split(y);
        var core = CompareParts(xCore.Split('.'), yCore.Split('.'), padMissing: true);
        if (core != 0)
        {
            return core;
        }

        if (xPre is null || yPre is null)
        {
            return xPre is null ? (yPre is null ? 0 : 1) : -1;
        }

        return CompareParts(xPre.Split('.'), yPre.Split('.'), padMissing: false);
    }

    private static (string Core, string? Pre) Split(string version)
    {
        var withoutBuild = version.Split('+')[0];
        var dash = withoutBuild.IndexOf('-', StringComparison.Ordinal);
        return dash < 0 ? (withoutBuild, null) : (withoutBuild[..dash], withoutBuild[(dash + 1)..]);
    }

    private static int CompareParts(string[] x, string[] y, bool padMissing)
    {
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            if (i >= x.Length || i >= y.Length)
            {
                if (!padMissing)
                {
                    return x.Length.CompareTo(y.Length);
                }

                // 1.0 equals 1.0.0, and 1.0.1 is newer than 1.0.
                var rest = i >= x.Length ? y[i] : x[i];
                var zero = long.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n == 0;
                if (zero)
                {
                    continue;
                }

                return i >= x.Length ? -1 : 1;
            }

            var xNumeric = long.TryParse(x[i], NumberStyles.None, CultureInfo.InvariantCulture, out var xn);
            var yNumeric = long.TryParse(y[i], NumberStyles.None, CultureInfo.InvariantCulture, out var yn);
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

        return 0;
    }
}
