namespace Flock.Providers.PyPI.Tests;

public sealed class Pep440VersionTests
{
    [Theory]
    [InlineData("1.0.dev1", "1.0a1")]
    [InlineData("1.0a1", "1.0b2")]
    [InlineData("1.0b2", "1.0rc1")]
    [InlineData("1.0rc1", "1.0")]
    [InlineData("1.0", "1.0.post1")]
    [InlineData("1.0.post1", "1.1")]
    [InlineData("1.9", "1.10")]
    [InlineData("2.9.0", "2.9.0.post0")]
    [InlineData("2024.1", "1!0.1")]
    public void Versions_order_as_pep_440_says(string older, string newer)
    {
        Assert.True(Pep440Version.TryParse(older)!.CompareTo(Pep440Version.TryParse(newer)) < 0, $"{older} < {newer}");
    }

    [Fact]
    public void Trailing_zeros_do_not_matter()
    {
        Assert.Equal(0, Pep440Version.TryParse("1.0")!.CompareTo(Pep440Version.TryParse("1.0.0")));
    }

    [Fact]
    public void Something_that_is_not_a_version_is_null()
    {
        Assert.Null(Pep440Version.TryParse("latest"));
    }
}
