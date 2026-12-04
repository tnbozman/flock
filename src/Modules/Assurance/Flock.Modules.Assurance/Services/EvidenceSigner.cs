using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Assurance.Services;

/// <summary>
/// Signs sealed days as DSSE envelopes (https://github.com/secure-systems-lab/dsse) with the ECDSA P-256 key
/// the super admin gave flock. Without a key, nothing is signed and no day is sealed: evidence is never
/// published unsigned.
/// </summary>
public interface IEvidenceSigner
{
    /// <summary>False when no key is configured.</summary>
    bool IsConfigured { get; }

    /// <summary>The key's id: the first 16 hex digits of the SHA-256 of its public key (SubjectPublicKeyInfo, DER).</summary>
    string? KeyId { get; }

    /// <summary>The public key in PEM, for verifying offline (for example with <c>cosign verify-blob</c> or OpenSSL).</summary>
    string? PublicKeyPem { get; }

    /// <summary>True when the key is throwaway (development and journey tests only).</summary>
    bool IsEphemeral { get; }

    /// <summary>A DSSE envelope over <paramref name="payload"/>.</summary>
    JsonObject Sign(string payloadType, byte[] payload);
}

internal sealed partial class EvidenceSigner : IEvidenceSigner, IDisposable
{
    private readonly ECDsa? _key;

    public EvidenceSigner(IOptions<AssuranceOptions> options, ILogger<EvidenceSigner> logger)
    {
        var signing = options.Value.Signing;
        var pem = signing.Key;
        if (string.IsNullOrWhiteSpace(pem) && !string.IsNullOrWhiteSpace(signing.KeyFile))
        {
            pem = File.ReadAllText(signing.KeyFile);
        }

        if (!string.IsNullOrWhiteSpace(pem))
        {
            _key = ECDsa.Create();
            _key.ImportFromPem(pem);
            if (_key.KeySize != 256)
            {
                throw new InvalidOperationException("The evidence signing key must be an ECDSA P-256 key.");
            }
        }
        else if (signing.Ephemeral)
        {
            _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            IsEphemeral = true;
            LogEphemeral(logger);
        }
        else
        {
            LogNoKey(logger);
            return;
        }

        var spki = _key.ExportSubjectPublicKeyInfo();
        KeyId = Convert.ToHexStringLower(SHA256.HashData(spki))[..16];
        PublicKeyPem = PemEncoding.WriteString("PUBLIC KEY", spki) + "\n";
    }

    public bool IsConfigured => _key is not null;

    public string? KeyId { get; }

    public string? PublicKeyPem { get; }

    public bool IsEphemeral { get; }

    public JsonObject Sign(string payloadType, byte[] payload)
    {
        if (_key is null)
        {
            throw new InvalidOperationException("No evidence signing key is configured.");
        }

        var signature = _key.SignData(Pae(payloadType, payload), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return new JsonObject
        {
            ["payloadType"] = payloadType,
            ["payload"] = Convert.ToBase64String(payload),
            ["signatures"] = new JsonArray(new JsonObject { ["keyid"] = KeyId, ["sig"] = Convert.ToBase64String(signature) }),
        };
    }

    /// <summary>DSSE's pre-authentication encoding: what is actually signed.</summary>
    public static byte[] Pae(string payloadType, byte[] payload)
    {
        var type = Encoding.UTF8.GetBytes(payloadType);
        var header = Encoding.UTF8.GetBytes($"DSSEv1 {type.Length} {payloadType} {payload.Length} ");
        return [.. header, .. payload];
    }

    public void Dispose() => _key?.Dispose();

    [LoggerMessage(EventId = 12020, Level = LogLevel.Warning, Message = "No evidence signing key (Assurance:Signing:Key or KeyFile): days won't be sealed until one is configured")]
    private static partial void LogNoKey(ILogger logger);

    [LoggerMessage(EventId = 12021, Level = LogLevel.Warning, Message = "Signing evidence with a throwaway key (Assurance:Signing:Ephemeral). Use this for development only")]
    private static partial void LogEphemeral(ILogger logger);
}
