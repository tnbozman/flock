using Flock.Providers.Sdk;
using Flock.Tests.Fixtures;

namespace Flock.Providers.PyPI.Tests;

public sealed class RequirementsReaderTests
{
    private static Lockfile Read() => RequirementsReader.Read(File.ReadAllText(RecordedUpstream.Fixture("pypi", "requirements.txt")));

    [Fact]
    public void Every_pinned_requirement_is_a_package_with_its_normalised_name()
    {
        var lockfile = Read();

        Assert.Equal(
            ["python-dateutil@2.9.0.post0", "requests@2.32.3", "six@1.17.0"],
            lockfile.Packages.Select(p => $"{p.Name}@{p.Version}"));
    }

    [Fact]
    public void Hashes_become_the_release_digest_upstream_gives()
    {
        var six = Read().Packages.Single(p => p.Name == "six");

        Assert.Equal(PyPIProject.Digest([RecordedUpstream.Six1170SdistSha256, RecordedUpstream.Six1170WheelSha256]), six.Integrity);
        Assert.Null(Read().Packages.Single(p => p.Name == "python-dateutil").Integrity);
    }

    [Fact]
    public void Via_annotations_tell_direct_from_transitive()
    {
        var packages = Read().Packages.ToDictionary(p => p.Name);

        Assert.True(packages["requests"].Direct);
        Assert.True(packages["python-dateutil"].Direct);
        Assert.False(packages["six"].Direct);
    }

    [Fact]
    public void Editable_installs_and_urls_are_listed_and_left_out()
    {
        var skipped = Read().Skipped;

        Assert.Equal(2, skipped.Count);
        Assert.Contains(skipped, s => s.Contains("-e ./libs/billing-core", StringComparison.Ordinal));
        Assert.Contains(skipped, s => s.Contains("internal-tool", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_annotations_everything_is_direct()
    {
        var lockfile = RequirementsReader.Read("six==1.17.0\nrequests===2.32.3\n");

        Assert.All(lockfile.Packages, p => Assert.True(p.Direct));
    }

    [Theory]
    [InlineData("requests>=2.31")]
    [InlineData("requests")]
    [InlineData("requests==2.*")]
    [InlineData("{\"lockfileVersion\": 3}")]
    public void A_file_that_does_not_pin_versions_is_not_a_lockfile(string content)
    {
        var ex = Assert.Throws<InvalidLockfileException>(() => RequirementsReader.Read(content));

        Assert.Contains("--generate-hashes", ex.Message, StringComparison.Ordinal);
    }
}
