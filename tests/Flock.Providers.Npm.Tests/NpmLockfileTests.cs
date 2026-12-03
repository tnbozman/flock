using Flock.Providers.Sdk;
using Flock.Tests.Fixtures;
using Microsoft.Extensions.Options;

namespace Flock.Providers.Npm.Tests;

/// <summary>Reading package-lock.json into the full tree it pins.</summary>
public sealed class NpmLockfileTests
{
    private static readonly NpmProvider Provider = new(null!, Options.Create(new NpmProviderOptions()));

    private static Lockfile Read(string content) => Provider.ReadLockfile(content);

    [Fact]
    public void Every_registry_package_in_the_tree_is_read_once_with_its_hash()
    {
        var lockfile = Read(File.ReadAllText(RecordedUpstream.Fixture("npm", "package-lock.json")));

        Assert.Equal(
            ["@types/node@22.2.0", "left-pad@1.2.0", "left-pad@1.3.0"],
            lockfile.Packages.Select(p => $"{p.Name}@{p.Version}"));
        var leftPad = lockfile.Packages.Single(p => p.Version == "1.3.0");
        Assert.Equal(RecordedUpstream.LeftPad130Integrity, leftPad.Integrity!.ToString());
        Assert.True(leftPad.Direct);
        Assert.False(leftPad.Development);
    }

    [Fact]
    public void Direct_and_development_dependencies_are_told_apart_from_transitive_ones()
    {
        var lockfile = Read(File.ReadAllText(RecordedUpstream.Fixture("npm", "package-lock.json")));

        var types = lockfile.Packages.Single(p => p.Name == "@types/node");
        var nested = lockfile.Packages.Single(p => p.Version == "1.2.0");
        Assert.True(types.Direct);
        Assert.True(types.Development);
        Assert.False(nested.Direct);
    }

    [Fact]
    public void Git_dependencies_and_workspace_links_are_skipped_with_a_reason()
    {
        var lockfile = Read(File.ReadAllText(RecordedUpstream.Fixture("npm", "package-lock.json")));

        Assert.Equal(2, lockfile.Skipped.Count);
        Assert.Contains(lockfile.Skipped, s => s.Contains("forked", StringComparison.Ordinal) && s.Contains("git", StringComparison.Ordinal));
        Assert.Contains(lockfile.Skipped, s => s.Contains("internal-lib", StringComparison.Ordinal));
    }

    [Fact]
    public void Aliased_packages_are_read_under_their_real_name()
    {
        var lockfile = Read("""
            {"lockfileVersion":3,"packages":{"":{"dependencies":{"pad":"npm:left-pad@1.3.0"}},
             "node_modules/pad":{"name":"left-pad","version":"1.3.0","resolved":"https://registry.npmjs.org/left-pad/-/left-pad-1.3.0.tgz",
             "integrity":"sha512-XI5MPzVNApjAyhQzphX8BkmKsKUxD4LdyK24iZeQGinBN9yTQT3bFlCBy/aVx2HrNcqQGsdot8ghrjyrvMCoEA=="}}}
            """);

        var package = Assert.Single(lockfile.Packages);
        Assert.Equal("left-pad", package.Name);
        Assert.True(package.Direct);
    }

    [Fact]
    public void A_missing_or_weak_hash_is_read_as_no_hash()
    {
        var lockfile = Read("""
            {"lockfileVersion":2,"packages":{"":{},
             "node_modules/old":{"version":"1.0.0","resolved":"https://registry.npmjs.org/old/-/old-1.0.0.tgz","integrity":"sha1-W4o6d2Xf4AEmHd6RVYnngvjJTR4="},
             "node_modules/none":{"version":"2.0.0","resolved":"https://registry.npmjs.org/none/-/none-2.0.0.tgz"}}}
            """);

        Assert.All(lockfile.Packages, p => Assert.Null(p.Integrity));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"lockfileVersion":1,"dependencies":{}}""")]
    [InlineData("""{"lockfileVersion":3}""")]
    public void Anything_else_is_refused_with_what_to_do(string content)
    {
        var error = Assert.Throws<InvalidLockfileException>(() => Read(content));

        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public void Lockfile_v1_asks_for_a_newer_npm()
    {
        var error = Assert.Throws<InvalidLockfileException>(() => Read("""{"lockfileVersion":1,"dependencies":{}}"""));

        Assert.Contains("npm 7", error.Message, StringComparison.Ordinal);
    }
}
