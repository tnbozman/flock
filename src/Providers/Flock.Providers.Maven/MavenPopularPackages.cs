namespace Flock.Providers.Maven;

/// <summary>
/// Spots typosquats: coordinates a slip away from an artifact most JVM code depends on, or a popular
/// artifact id published under another group. A match is evidence for a reviewer, not a verdict.
/// </summary>
internal static class MavenPopularPackages
{
    /// <summary>Some of the most depended-on artifacts on Maven Central, as <c>group/artifact</c>.</summary>
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "org.slf4j/slf4j-api", "org.slf4j/slf4j-simple", "ch.qos.logback/logback-classic", "ch.qos.logback/logback-core",
        "org.apache.logging.log4j/log4j-core", "org.apache.logging.log4j/log4j-api", "com.google.guava/guava",
        "com.fasterxml.jackson.core/jackson-databind", "com.fasterxml.jackson.core/jackson-core", "com.fasterxml.jackson.core/jackson-annotations",
        "org.apache.commons/commons-lang3", "org.apache.commons/commons-text", "org.apache.commons/commons-collections4", "commons-io/commons-io",
        "commons-codec/commons-codec", "org.apache.httpcomponents/httpclient", "org.apache.httpcomponents.client5/httpclient5",
        "com.squareup.okhttp3/okhttp", "com.squareup.retrofit2/retrofit", "com.google.code.gson/gson", "org.yaml/snakeyaml",
        "org.junit.jupiter/junit-jupiter-api", "org.junit.jupiter/junit-jupiter", "junit/junit", "org.mockito/mockito-core",
        "org.assertj/assertj-core", "org.springframework/spring-core", "org.springframework/spring-context", "org.springframework/spring-web",
        "org.springframework.boot/spring-boot-starter", "org.springframework.boot/spring-boot-starter-web", "org.projectlombok/lombok",
        "org.jetbrains.kotlin/kotlin-stdlib", "org.jetbrains.kotlinx/kotlinx-coroutines-core", "io.netty/netty-all", "io.netty/netty-handler",
        "org.hibernate.orm/hibernate-core", "org.postgresql/postgresql", "com.mysql/mysql-connector-j", "com.h2database/h2",
        "io.projectreactor/reactor-core", "io.micrometer/micrometer-core", "com.google.protobuf/protobuf-java", "io.grpc/grpc-core",
        "org.bouncycastle/bcprov-jdk18on", "software.amazon.awssdk/s3", "com.amazonaws/aws-java-sdk-core", "org.jspecify/jspecify",
    };

    private const int MinimumLength = 4;

    /// <summary>The popular artifact <paramref name="coordinates"/> look like a slip of, or null.</summary>
    public static string? Resembles(MavenCoordinates coordinates)
    {
        var name = coordinates.Name;
        if (Names.Contains(name))
        {
            return null;
        }

        foreach (var popular in Names.Order(StringComparer.Ordinal))
        {
            var (group, artifact) = (popular[..popular.IndexOf('/', StringComparison.Ordinal)], popular[(popular.IndexOf('/', StringComparison.Ordinal) + 1)..]);
            var sameGroup = group == coordinates.Group;
            var sameArtifact = artifact == coordinates.Artifact;

            // A popular artifact id under a group that doesn't own it, or a near-miss of either half.
            if ((sameArtifact && artifact.Length >= MinimumLength && !sameGroup && IsLookalikeGroup(coordinates.Group, group))
                || (sameGroup && artifact.Length >= MinimumLength && OneSlip(coordinates.Artifact, artifact))
                || (sameArtifact && OneSlip(coordinates.Group, group)))
            {
                return popular.Replace('/', ':');
            }
        }

        return null;
    }

    // "com.google.guava" and "com.goog1e.guava", or "io.github.someone" republishing "guava".
    private static bool IsLookalikeGroup(string group, string popular) =>
        OneSlip(group, popular) || group.EndsWith("." + popular.Split('.')[^1], StringComparison.Ordinal);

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
