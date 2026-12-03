using System.Globalization;
using System.Text.RegularExpressions;

namespace Flock.Providers.PyPI;

/// <summary>
/// A version as PEP 440 orders them: epoch, release, then pre-release, post-release and
/// development parts. Local versions (<c>+local</c>) are compared by their public part only.
/// </summary>
internal sealed partial record Pep440Version(int Epoch, IReadOnlyList<long> Release, (int Kind, long Number)? Pre, long? Post, long? Dev)
    : IComparable<Pep440Version>
{
    [GeneratedRegex(
        @"^v?(?:(?<epoch>\d+)!)?(?<release>\d+(?:\.\d+)*)(?:[-_.]?(?<pre>a|b|c|rc|alpha|beta|pre|preview)[-_.]?(?<pren>\d+)?)?(?:-(?<postimplicit>\d+)|[-_.]?(?<postmark>post|rev|r)[-_.]?(?<post>\d+)?)?(?:[-_.]?(?<devmark>dev)[-_.]?(?<dev>\d+)?)?(?:\+[a-z0-9]+(?:[-_.][a-z0-9]+)*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static Pep440Version? TryParse(string? text)
    {
        var match = text is null ? null : Pattern().Match(text.Trim());
        if (match is null || !match.Success)
        {
            return null;
        }

        var release = match.Groups["release"].Value.Split('.').Select(p => long.Parse(p, CultureInfo.InvariantCulture)).ToList();
        while (release.Count > 1 && release[^1] == 0)
        {
            release.RemoveAt(release.Count - 1);
        }

        (int, long)? pre = match.Groups["pre"].Success
            ? (match.Groups["pre"].Value.ToUpperInvariant() switch { "A" or "ALPHA" => 0, "B" or "BETA" => 1, _ => 2 }, Number(match.Groups["pren"]) ?? 0)
            : null;
        var post = match.Groups["postimplicit"].Success ? Number(match.Groups["postimplicit"])
            : match.Groups["postmark"].Success ? Number(match.Groups["post"]) ?? 0
            : null;
        var dev = match.Groups["devmark"].Success ? Number(match.Groups["dev"]) ?? 0 : (long?)null;
        var epoch = match.Groups["epoch"].Success ? int.Parse(match.Groups["epoch"].Value, CultureInfo.InvariantCulture) : 0;
        return new Pep440Version(epoch, release, pre, post, dev);
    }

    private static long? Number(Group group) =>
        group.Success && group.Value.Length > 0 ? long.Parse(group.Value, CultureInfo.InvariantCulture) : null;

    public bool IsPrerelease => Pre is not null || Dev is not null;

    public int CompareTo(Pep440Version? other)
    {
        if (other is null)
        {
            return 1;
        }

        var c = Epoch.CompareTo(other.Epoch);
        if (c != 0)
        {
            return c;
        }

        for (var i = 0; i < Math.Max(Release.Count, other.Release.Count); i++)
        {
            c = (i < Release.Count ? Release[i] : 0).CompareTo(i < other.Release.Count ? other.Release[i] : 0);
            if (c != 0)
            {
                return c;
            }
        }

        c = PreKey(this).CompareTo(PreKey(other));
        if (c != 0)
        {
            return c;
        }

        c = (Post ?? -1).CompareTo(other.Post ?? -1);
        if (c != 0)
        {
            return c;
        }

        // A development release comes before the release it leads to.
        return (Dev ?? long.MaxValue).CompareTo(other.Dev ?? long.MaxValue);
    }

    // 1.0.dev1 < 1.0a1 < 1.0b1 < 1.0rc1 < 1.0
    private static (int, long) PreKey(Pep440Version v) => v.Pre switch
    {
        { } pre => pre,
        null when v.Dev is not null && v.Post is null => (-1, 0),
        _ => (3, 0),
    };
}
