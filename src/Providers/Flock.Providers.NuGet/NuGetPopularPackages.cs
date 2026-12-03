namespace Flock.Providers.NuGet;

/// <summary>
/// Spots typosquats: ids a slip away from a package most .NET code depends on. A match is evidence
/// for a reviewer, not a verdict; plenty of honest packages have close names.
/// </summary>
internal static class NuGetPopularPackages
{
    /// <summary>Some of the most downloaded packages on nuget.org, lower case. Squatters copy these.</summary>
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "newtonsoft.json", "serilog", "serilog.sinks.console", "serilog.sinks.file", "serilog.aspnetcore", "automapper",
        "fluentvalidation", "fluentassertions", "moq", "nsubstitute", "xunit", "nunit", "mstest.testframework", "polly",
        "dapper", "mediatr", "swashbuckle.aspnetcore", "castle.core", "awssdk.core", "azure.identity", "azure.core",
        "stackexchange.redis", "npgsql", "humanizer.core", "bogus", "restsharp", "nlog", "log4net", "autofac",
        "microsoft.extensions.logging", "microsoft.extensions.dependencyinjection", "microsoft.entityframeworkcore",
        "microsoft.data.sqlclient", "system.text.json", "system.memory", "system.buffers", "grpc.net.client",
        "google.protobuf", "csvhelper", "hangfire.core", "masstransit", "rabbitmq.client", "identitymodel",
        "microsoft.identity.client", "bouncycastle.cryptography", "sharpziplib", "htmlagilitypack", "quartz",
    };

    private const int MinimumLength = 5;

    /// <summary>The popular package <paramref name="id"/> (lower case) looks like a slip of, or null.</summary>
    public static string? Resembles(string id)
    {
        id = id.ToLowerInvariant();
        if (id.Length < MinimumLength || Names.Contains(id))
        {
            return null;
        }

        var squashed = Squash(id);
        foreach (var popular in Names.Order(StringComparer.Ordinal))
        {
            if (Squash(popular) == squashed || OneSlip(id, popular))
            {
                return popular;
            }
        }

        return null;
    }

    private static string Squash(string id) => new([.. id.Where(char.IsAsciiLetterOrDigit)]);

    /// <summary>One letter added, dropped, changed or two swapped.</summary>
    private static bool OneSlip(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1)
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
            if (a[(i + 1)..] == b[(i + 1)..])
            {
                return true;
            }

            return i + 1 < a.Length && a[i] == b[i + 1] && a[i + 1] == b[i] && a[(i + 2)..] == b[(i + 2)..];
        }

        return a.Length > b.Length ? a[(i + 1)..] == b[i..] : a[i..] == b[(i + 1)..];
    }
}
