namespace Flock.Providers.PyPI;

/// <summary>
/// Spots typosquats: names a slip away from a project most Python code depends on. A match is
/// evidence for a reviewer, not a verdict; plenty of honest projects have close names.
/// </summary>
internal static class PyPIPopularPackages
{
    /// <summary>Some of the most downloaded projects on PyPI, normalised. Squatters copy these.</summary>
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "boto3", "botocore", "urllib3", "requests", "setuptools", "certifi", "charset-normalizer", "idna",
        "typing-extensions", "python-dateutil", "packaging", "numpy", "pyyaml", "cryptography", "pandas",
        "pydantic", "attrs", "jmespath", "s3transfer", "protobuf", "cffi", "pycparser", "pip", "wheel",
        "jinja2", "markupsafe", "click", "pytz", "colorama", "pyjwt", "rsa", "pyasn1", "grpcio",
        "aiohttp", "fastapi", "flask", "django", "sqlalchemy", "pytest", "virtualenv", "filelock",
        "platformdirs", "tomli", "wrapt", "psutil", "pillow", "scipy", "matplotlib", "openai", "httpx",
        "beautifulsoup4", "lxml", "tqdm", "pyparsing", "six", "docutils", "requests-oauthlib", "oauthlib",
        "google-api-core", "googleapis-common-protos", "werkzeug", "pygments", "rich", "tensorflow", "torch",
    };

    private const int MinimumLength = 4;

    /// <summary>The popular project <paramref name="name"/> (normalised) looks like a slip of, or null.</summary>
    public static string? Resembles(string name)
    {
        if (name.Length < MinimumLength || Names.Contains(name))
        {
            return null;
        }

        var squashed = Squash(name);
        foreach (var popular in Names.Where(p => p.Length >= MinimumLength).Order(StringComparer.Ordinal))
        {
            if (Squash(popular) == squashed || OneSlip(name, popular))
            {
                return popular;
            }
        }

        return null;
    }

    // "python-dateutil", "python_dateutil" and "pythondateutil" read the same to a person typing them.
    private static string Squash(string name) =>
        new([.. name.Where(c => c is not ('-' or '_' or '.'))]);

    /// <summary>One insertion, deletion, substitution or swap of neighbours (Damerau-Levenshtein distance 1).</summary>
    private static bool OneSlip(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1 || a == b)
        {
            return false;
        }

        var i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i])
        {
            i++;
        }

        if (a.Length == b.Length)
        {
            return a[(i + 1)..] == b[(i + 1)..]
                || (i + 1 < a.Length && a[i] == b[i + 1] && a[i + 1] == b[i] && a[(i + 2)..] == b[(i + 2)..]);
        }

        return a.Length > b.Length ? a[(i + 1)..] == b[i..] : a[i..] == b[(i + 1)..];
    }
}
