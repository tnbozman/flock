using System.Security.Cryptography;
using System.Text;
using Flock.Providers.Sdk;

namespace Flock.Modules.Gateway.Tests;

public sealed class IntegrityTests
{
    private const string LeftPad = "sha512-XI5MPzVNApjAyhQzphX8BkmKsKUxD4LdyK24iZeQGinBN9yTQT3bFlCBy/aVx2HrNcqQGsdot8ghrjyrvMCoEA==";

    [Fact]
    public void Round_trips_npm_integrity()
    {
        var integrity = Integrity.Parse(LeftPad);

        Assert.Equal("sha512", integrity.Algorithm);
        Assert.Equal(LeftPad, integrity.ToString());
        Assert.Equal(integrity, Integrity.Parse(LeftPad));
    }

    [Theory]
    [InlineData("sha1-W4o6d2Xf4AEmHd6RVYnngvjJTR4=")]
    [InlineData("md5-abc")]
    [InlineData("sha512-not-base64")]
    [InlineData("sha512-AAAA")]
    [InlineData("5b8a3a7765dfe001261dde915589e782f8c94d1e")]
    [InlineData("")]
    public void Weak_or_malformed_hashes_are_refused(string value)
    {
        Assert.False(Integrity.TryParse(value, out _));
    }

    [Fact]
    public void The_strongest_of_several_hashes_is_used()
    {
        var sha256 = "sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("x")));

        Assert.Equal("sha512", Integrity.Strongest($"sha1-W4o6d2Xf4AEmHd6RVYnngvjJTR4= {sha256} {LeftPad}")!.Algorithm);
        Assert.Null(Integrity.Strongest("sha1-W4o6d2Xf4AEmHd6RVYnngvjJTR4="));
    }

    [Fact]
    public void Different_content_does_not_match()
    {
        var a = Integrity.FromDigest("sha256", SHA256.HashData("a"u8));

        Assert.True(a.Matches(SHA256.HashData("a"u8)));
        Assert.False(a.Matches(SHA256.HashData("b"u8)));
    }
}
