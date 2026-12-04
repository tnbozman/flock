using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Flock.Modules.Notifications.Services;

/// <summary>
/// Signs a webhook delivery as Standard Webhooks specifies (https://www.standardwebhooks.com), so the receiver
/// can tell it came from flock, unchanged, and recently. Receivers verify with any Standard Webhooks library.
/// </summary>
public static class WebhookSignature
{
    public const string IdHeader = "webhook-id";
    public const string TimestampHeader = "webhook-timestamp";
    public const string SignatureHeader = "webhook-signature";
    private const string SecretPrefix = "whsec_";

    /// <summary>Adds the three headers to <paramref name="content"/>, signing exactly the bytes it will send.</summary>
    public static async Task SignAsync(HttpContent content, string secret, string id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var body = await content.ReadAsByteArrayAsync(cancellationToken);
        var timestamp = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        content.Headers.Add(IdHeader, id);
        content.Headers.Add(TimestampHeader, timestamp);
        content.Headers.Add(SignatureHeader, Sign(secret, id, timestamp, body));
    }

    /// <summary>The <c>webhook-signature</c> value: <c>v1,</c> and the base64 HMAC-SHA256 of <c>id.timestamp.body</c>.</summary>
    public static string Sign(string secret, string id, string timestamp, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(body);
        var key = secret.StartsWith(SecretPrefix, StringComparison.Ordinal) ? Convert.FromBase64String(secret[SecretPrefix.Length..]) : Encoding.UTF8.GetBytes(secret);
        byte[] signed = [.. Encoding.UTF8.GetBytes($"{id}.{timestamp}."), .. body];
        return "v1," + Convert.ToBase64String(HMACSHA256.HashData(key, signed));
    }
}
