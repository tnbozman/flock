using Flock.BuildingBlocks.Packages;

namespace Flock.BuildingBlocks.Tests;

public sealed class VersionOrderTests
{
    [Theory]
    [InlineData("1.3.0", "1.2.0")]
    [InlineData("1.10.0", "1.9.0")]
    [InlineData("2.0.0", "2.0.0-rc.1")]
    [InlineData("2.0.0-rc.2", "2.0.0-rc.1")]
    [InlineData("2.0.0-rc.10", "2.0.0-rc.9")]
    [InlineData("13.0.3", "13.0.3-beta")]
    [InlineData("2024.1", "2023.12.1")]
    [InlineData("1.0.1", "1.0")]
    public void Newer_versions_sort_after_older_ones(string newer, string older)
    {
        Assert.True(VersionOrder.Instance.Compare(newer, older) > 0);
        Assert.True(VersionOrder.Instance.Compare(older, newer) < 0);
    }

    [Fact]
    public void Equal_versions_compare_equal()
    {
        Assert.Equal(0, VersionOrder.Instance.Compare("1.3.0", "1.3.0"));
    }

    [Theory]
    [InlineData("npm", "left-pad", "1.3.0", "pkg:npm/left-pad@1.3.0")]
    [InlineData("npm", "@types/node", "22.0.0", "pkg:npm/%40types/node@22.0.0")]
    [InlineData("nuget", "Newtonsoft.Json", "13.0.3", "pkg:nuget/Newtonsoft.Json@13.0.3")]
    public void Package_urls_are_built_from_an_ecosystem_name(string ecosystem, string name, string version, string purl)
    {
        Assert.Equal(purl, PackageUrl.Create(ecosystem, name, version).ToString());
    }
}
