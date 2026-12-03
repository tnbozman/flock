using Flock.BuildingBlocks.Packages;

namespace Flock.BuildingBlocks.Tests;

public sealed class PackageUrlTests
{
    [Theory]
    [InlineData("pkg:npm/left-pad@1.3.0", "npm", null, "left-pad", "1.3.0")]
    [InlineData("pkg:npm/%40angular/core@17.0.1", "npm", "@angular", "core", "17.0.1")]
    [InlineData("pkg:pypi/requests@2.32.3", "pypi", null, "requests", "2.32.3")]
    [InlineData("pkg:nuget/Newtonsoft.Json@13.0.3", "nuget", null, "Newtonsoft.Json", "13.0.3")]
    [InlineData("pkg:oci/debian@sha256%3Aabc123?repository_url=docker.io/library", "oci", null, "debian", "sha256:abc123")]
    [InlineData("pkg:NPM/left-pad", "npm", null, "left-pad", null)]
    public void Parses_package_urls(string value, string type, string? ns, string name, string? version)
    {
        Assert.True(PackageUrl.TryParse(value, out var purl));
        Assert.Equal(new PackageUrl(type, ns, name, version), purl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("npm/left-pad@1.0.0")]
    [InlineData("pkg:npm")]
    [InlineData("pkg:npm/left-pad@")]
    [InlineData("pkg://left-pad@1.0.0")]
    public void Rejects_malformed_values(string? value)
    {
        Assert.False(PackageUrl.TryParse(value, out _));
    }

    [Fact]
    public void Scoped_npm_names_keep_their_scope()
    {
        Assert.True(PackageUrl.TryParse("pkg:npm/%40types/node@22.0.0", out var purl));
        Assert.Equal("@types/node", purl.FullName);
        Assert.Equal("pkg:npm/%40types/node@22.0.0", purl.ToString());
    }
}
