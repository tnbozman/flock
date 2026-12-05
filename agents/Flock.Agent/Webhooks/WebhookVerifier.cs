using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Flock.Agent.Webhooks;

/// <summary>Why an event was refused before anything read it.</summary>
public enum WebhookRejection
{
    None,
    MissingHeaders,
    Stale,
    BadSignature,
}

/// <summary>
/// Checks a delivery the Standard Webhooks way (https://www.standardwebhooks.com), as flock signs it: the
/// <c>webhook-signature</c> holds one or more <c>v1,</c> base64 HMAC-SHA256 values of <c>id.timestamp.body</c>,
/// keyed with the secret's bytes. Anything unsigned, wrongly signed or more than five minutes off is refused.
/// </summary>
public sealed class WebhookVerifier(IOptions<AgentOptions> options, TimeProvider clock)
{
    public const string IdHeader = "webhook-id";
    public const string TimestampHeader = "webhook-timestamp";
    public const string SignatureHeader = "webhook-signature";
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);
    private const string SecretPrefix = "whsec_";

    public WebhookRejection Verify(string? id, string? timestamp, string? signatures, ReadOnlySpan<byte> body)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(timestamp) || string.IsNullOrWhiteSpace(signatures))
        {
            return WebhookRejection.MissingHeaders;
        }

        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds() ||
            (clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() > Tolerance)
        {
            return WebhookRejection.Stale;
        }

        var expected = Sign(options.Value.WebhookSecret, id, timestamp, body);
        Span<byte> given = stackalloc byte[64];
        foreach (var candidate in signatures.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!candidate.StartsWith("v1,", StringComparison.Ordinal))
            {
                continue;
            }

            if (Convert.TryFromBase64String(candidate[3..], given, out var written) &&
                CryptographicOperations.FixedTimeEquals(given[..written], expected))
            {
                return WebhookRejection.None;
            }
        }

        return WebhookRejection.BadSignature;
    }

    /// <summary>The HMAC-SHA256 of <c>id.timestamp.body</c> under <paramref name="secret"/>.</summary>
    public static byte[] Sign(string secret, string id, string timestamp, ReadOnlySpan<byte> body)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);
        var key = secret.StartsWith(SecretPrefix, StringComparison.Ordinal)
            ? Convert.FromBase64String(secret[SecretPrefix.Length..])
            : Encoding.UTF8.GetBytes(secret);
        byte[] signed = [.. Encoding.UTF8.GetBytes($"{id}.{timestamp}."), .. body];
        return HMACSHA256.HashData(key, signed);
    }
}
