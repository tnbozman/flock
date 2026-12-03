using System.Globalization;

namespace Flock.Providers.Npm;

/// <summary>Just enough Semantic Versioning 2.0 precedence to pick a <c>latest</c> tag.</summary>
internal sealed class SemanticVersion : IComparable<SemanticVersion>
{
    private readonly long[] _core;
    private readonly string[] _prerelease;

    private SemanticVersion(long[] core, string[] prerelease)
    {
        _core = core;
        _prerelease = prerelease;
    }

    public bool IsPrerelease => _prerelease.Length > 0;

    public static SemanticVersion? TryParse(string value)
    {
        var withoutBuild = value.Split('+')[0];
        var dash = withoutBuild.IndexOf('-', StringComparison.Ordinal);
        var core = (dash >= 0 ? withoutBuild[..dash] : withoutBuild).Split('.');
        if (core.Length != 3)
        {
            return null;
        }

        var numbers = new long[3];
        for (var i = 0; i < 3; i++)
        {
            if (!long.TryParse(core[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }

        return new SemanticVersion(numbers, dash >= 0 ? withoutBuild[(dash + 1)..].Split('.') : []);
    }

    public int CompareTo(SemanticVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        for (var i = 0; i < 3; i++)
        {
            var c = _core[i].CompareTo(other._core[i]);
            if (c != 0)
            {
                return c;
            }
        }

        if (_prerelease.Length == 0 || other._prerelease.Length == 0)
        {
            return other._prerelease.Length.CompareTo(_prerelease.Length);
        }

        for (var i = 0; i < Math.Min(_prerelease.Length, other._prerelease.Length); i++)
        {
            var a = _prerelease[i];
            var b = other._prerelease[i];
            var aNumeric = long.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out var an);
            var bNumeric = long.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out var bn);
            var c = (aNumeric, bNumeric) switch
            {
                (true, true) => an.CompareTo(bn),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(a, b),
            };
            if (c != 0)
            {
                return c;
            }
        }

        return _prerelease.Length.CompareTo(other._prerelease.Length);
    }
}
