using System.Text.RegularExpressions;

namespace Flock.Providers.PyPI;

/// <summary>Project names as PEP 503 and PEP 508 define them.</summary>
internal static partial class PyPINames
{
    [GeneratedRegex("^([A-Z0-9]|[A-Z0-9][A-Z0-9._-]*[A-Z0-9])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Valid();

    [GeneratedRegex("[-_.]+", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();

    public static bool IsValid(string name) => name.Length <= 200 && Valid().IsMatch(name);

    /// <summary>The normalised name (PEP 503): lower case, with runs of <c>-</c>, <c>_</c> and <c>.</c> as one <c>-</c>.</summary>
    public static string Normalize(string name) =>
#pragma warning disable CA1308 // PEP 503 normalises to lower case.
        Separators().Replace(name, "-").ToLowerInvariant();
#pragma warning restore CA1308
}
