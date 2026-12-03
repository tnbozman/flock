using System.Globalization;
using System.Numerics;

namespace Flock.Providers.Maven;

/// <summary>
/// Orders versions the way Maven's <c>ComparableVersion</c> does, closely enough to tell which version
/// came before another: numbers compare as numbers, and the qualifiers Maven knows rank
/// <c>alpha &lt; beta &lt; milestone &lt; rc &lt; snapshot &lt; release &lt; sp</c>, with any other
/// qualifier after <c>sp</c> in alphabetical order.
/// </summary>
internal sealed class MavenVersion : IComparer<string>
{
    public static readonly MavenVersion Instance = new();

    private static readonly string[] Qualifiers = ["alpha", "beta", "milestone", "rc", "snapshot", string.Empty, "sp"];

    public int Compare(string? x, string? y)
    {
        var a = Items(x ?? string.Empty);
        var b = Items(y ?? string.Empty);
        for (var i = 0; i < Math.Max(a.Count, b.Count); i++)
        {
            var left = i < a.Count ? a[i] : null;
            var right = i < b.Count ? b[i] : null;
            var compared = CompareItem(left, right);
            if (compared != 0)
            {
                return compared;
            }
        }

        return 0;
    }

    private static int CompareItem(object? left, object? right) => (left, right) switch
    {
        (null, null) => 0,
        (null, BigInteger n) => n.IsZero ? 0 : -1,
        (BigInteger n, null) => n.IsZero ? 0 : 1,
        (null, string q) => -Qualifier(q).CompareTo(Qualifier(string.Empty)),
        (string q, null) => Qualifier(q).CompareTo(Qualifier(string.Empty)),
        (BigInteger l, BigInteger r) => l.CompareTo(r),
        (BigInteger, string) => 1,
        (string, BigInteger) => -1,
        (string l, string r) => Qualifier(l).CompareTo(Qualifier(r)),
        _ => 0,
    };

    private static (int Rank, string Text) Qualifier(string q)
    {
        var known = Array.IndexOf(Qualifiers, q);
        return known >= 0 ? (known, string.Empty) : (Qualifiers.Length, q);
    }

    /// <summary>Splits on <c>.</c> and <c>-</c> and where digits meet letters, normalising Maven's aliases.</summary>
    private static List<object> Items(string version)
    {
        var items = new List<object>();
        var current = new System.Text.StringBuilder();
        bool? digits = null;
        void Flush()
        {
            if (current.Length == 0)
            {
                return;
            }

            var text = current.ToString();
            items.Add(digits == true ? BigInteger.Parse(text, CultureInfo.InvariantCulture) : Normalise(text));
            current.Clear();
        }

        foreach (var c in version)
        {
            if (c is '.' or '-' or '_')
            {
                Flush();
                digits = null;
                continue;
            }

            var isDigit = char.IsAsciiDigit(c);
            if (digits is { } wasDigit && wasDigit != isDigit)
            {
                Flush();
            }

            digits = isDigit;
            current.Append(c);
        }

        Flush();

        // Trailing zeros and release markers don't change a version: 1.0 == 1 == 1.0.0.ga
        while (items.Count > 1 && items[^1] is BigInteger n && n.IsZero || items.Count > 1 && items[^1] is string { Length: 0 })
        {
            items.RemoveAt(items.Count - 1);
        }

        return items;
    }

    private static string Normalise(string qualifier)
    {
#pragma warning disable CA1308 // Maven compares qualifiers case-insensitively, in lower case.
        var q = qualifier.ToLowerInvariant();
#pragma warning restore CA1308
        return q switch
        {
            "a" => "alpha",
            "b" => "beta",
            "m" => "milestone",
            "cr" => "rc",
            "ga" or "final" or "release" => string.Empty,
            _ => q,
        };
    }
}
