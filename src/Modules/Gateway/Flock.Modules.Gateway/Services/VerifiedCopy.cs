using System.Buffers;
using Flock.Providers.Sdk;

namespace Flock.Modules.Gateway.Services;

/// <summary>
/// Streams an artifact while hashing it, holding back the last chunk until the hash is known.
/// If the hash doesn't match the approved one, the tail is never written, so the client never
/// receives a complete unverified artifact. Nothing is kept once the copy ends.
/// </summary>
public static class VerifiedCopy
{
    /// <returns>True when every byte was written and the content matched <paramref name="expected"/>.</returns>
    public static async Task<bool> CopyAsync(Stream source, Stream destination, Integrity expected, CancellationToken cancellationToken, int bufferSize = 81920)
    {
        using var hasher = expected.CreateHasher();
        var current = ArrayPool<byte>.Shared.Rent(bufferSize);
        var pending = ArrayPool<byte>.Shared.Rent(bufferSize);
        try
        {
            var pendingLength = 0;
            int read;
            while ((read = await source.ReadAsync(current.AsMemory(0, bufferSize), cancellationToken)) > 0)
            {
                hasher.AppendData(current, 0, read);
                if (pendingLength > 0)
                {
                    await destination.WriteAsync(pending.AsMemory(0, pendingLength), cancellationToken);
                }

                (current, pending) = (pending, current);
                pendingLength = read;
            }

            if (!expected.Matches(hasher.GetHashAndReset()))
            {
                return false;
            }

            if (pendingLength > 0)
            {
                await destination.WriteAsync(pending.AsMemory(0, pendingLength), cancellationToken);
            }

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(current);
            ArrayPool<byte>.Shared.Return(pending);
        }
    }
}
