using System.Security.Cryptography;
using Flock.Modules.Gateway.Services;
using Flock.Providers.Sdk;

namespace Flock.Modules.Gateway.Tests;

public sealed class VerifiedCopyTests
{
    private static byte[] Bytes(int length)
    {
        var bytes = new byte[length];
        Random.Shared.NextBytes(bytes);
        return bytes;
    }

    private static Integrity Sha512(byte[] bytes) => Integrity.FromDigest("sha512", SHA512.HashData(bytes));

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(4096)]
    [InlineData(300_000)]
    public async Task Matching_content_is_copied_whole(int length)
    {
        var content = Bytes(length);
        using var destination = new MemoryStream();

        var ok = await VerifiedCopy.CopyAsync(new MemoryStream(content), destination, Sha512(content), CancellationToken.None, bufferSize: 4096);

        Assert.True(ok);
        Assert.Equal(content, destination.ToArray());
    }

    [Theory]
    [InlineData(10)]
    [InlineData(4096)]
    [InlineData(300_000)]
    public async Task Mismatched_content_never_arrives_whole(int length)
    {
        var content = Bytes(length);
        using var destination = new MemoryStream();

        var ok = await VerifiedCopy.CopyAsync(new MemoryStream(content), destination, Sha512(Bytes(16)), CancellationToken.None, bufferSize: 4096);

        Assert.False(ok);
        Assert.True(destination.Length < content.Length, "the tail must be held back");
    }

    [Fact]
    public async Task A_small_mismatched_artifact_sends_nothing_at_all()
    {
        var content = Bytes(100);
        using var destination = new MemoryStream();

        await VerifiedCopy.CopyAsync(new MemoryStream(content), destination, Sha512(Bytes(1)), CancellationToken.None);

        Assert.Equal(0, destination.Length);
    }
}
