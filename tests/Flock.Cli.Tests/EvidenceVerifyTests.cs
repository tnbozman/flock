using System.Collections;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Flock.Cli.Tests;

/// <summary>
/// Sprint 14: an auditor checks flock's sealed days offline with <c>flock evidence verify</c>: every signature, every
/// statement's digest, and the chain from each day to the day before, so a deleted, replaced or edited day shows.
/// </summary>
public sealed class EvidenceVerifyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("flock-evidence-").FullName;
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        _out.Dispose();
        _err.Dispose();
        _key.Dispose();
    }

    private string PublicKeyFile()
    {
        var path = Path.Combine(_dir, "..", Path.GetFileName(_dir) + ".pub");
        File.WriteAllText(path, PemEncoding.WriteString("PUBLIC KEY", _key.ExportSubjectPublicKeyInfo()));
        return path;
    }

    private async Task<int> Verify(params string[] args)
    {
        using var http = new HttpClient();
        return await Cli.RunAsync(["evidence", "verify", "--dir", _dir, .. args], new DictionaryEnvironment(new Hashtable()), http, _out, _err, default);
    }

    [Fact]
    public async Task Thirty_chained_signed_days_verify()
    {
        SealedDays.Write(_dir, _key, new DateOnly(2026, 11, 1), 30);

        var code = await Verify("--key", PublicKeyFile(), "--from", "2026-11-01", "--to", "2026-11-30");

        Assert.True(code == 0, _out + _err.ToString());
        Assert.Contains("30 days from 2026-11-01 to 2026-11-30 verified", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_deleted_day_shows_as_a_gap_the_next_day_points_at()
    {
        SealedDays.Write(_dir, _key, new DateOnly(2026, 11, 1), 30);
        var next = JsonNode.Parse(SealedDays.Payload(Path.Combine(_dir, "2026-11-15.dsse.json")))!["predicate"]!["previous"]!["sha256"]!.GetValue<string>();
        File.Delete(Path.Combine(_dir, "2026-11-14.dsse.json"));

        var code = await Verify("--key", PublicKeyFile());

        Assert.Equal(1, code);
        var report = _out.ToString();
        Assert.Contains("MISSING 2026-11-14", report, StringComparison.Ordinal);
        Assert.Contains($"2026-11-15 names it as the day before (sha256 {next})", report, StringComparison.Ordinal);
        Assert.Contains("1 day missing", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Days_missing_at_either_end_of_the_period_asked_for_show()
    {
        SealedDays.Write(_dir, _key, new DateOnly(2026, 11, 3), 3);

        var code = await Verify("--key", PublicKeyFile(), "--from", "2026-11-01", "--to", "2026-11-06");

        Assert.Equal(1, code);
        var report = _out.ToString();
        foreach (var missing in new[] { "2026-11-01", "2026-11-02", "2026-11-06" })
        {
            Assert.Contains($"MISSING {missing}", report, StringComparison.Ordinal);
        }

        Assert.Contains("3 days missing", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_edited_day_fails_its_signature()
    {
        SealedDays.Write(_dir, _key, new DateOnly(2026, 11, 1), 3);
        var file = Path.Combine(_dir, "2026-11-02.dsse.json");
        var envelope = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        var statement = JsonNode.Parse(SealedDays.Payload(file))!;
        statement["predicate"]!["summary"]!["failed"] = 0;
        envelope["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(statement.ToJsonString()));
        File.WriteAllText(file, envelope.ToJsonString());

        var code = await Verify("--key", PublicKeyFile());

        Assert.Equal(1, code);
        Assert.Contains("FAIL 2026-11-02: the signature doesn't verify", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_day_replaced_by_one_signed_again_breaks_the_chain()
    {
        SealedDays.Write(_dir, _key, new DateOnly(2026, 11, 1), 3);

        // Someone holding the key re-signs a different 2026-11-02: the signature is good, but 2026-11-03 still names the original.
        var replaced = SealedDays.Day(_key, new DateOnly(2026, 11, 2), previous: SealedDays.Payload(Path.Combine(_dir, "2026-11-01.dsse.json")), failed: 1);
        File.WriteAllText(Path.Combine(_dir, "2026-11-02.dsse.json"), replaced.Envelope);

        var code = await Verify("--key", PublicKeyFile());

        Assert.Equal(1, code);
        Assert.Contains("FAIL 2026-11-03: names a different 2026-11-02 as the day before", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_day_signed_with_a_key_the_auditor_did_not_give_fails()
    {
        SealedDays.Write(_dir, _key, new DateOnly(2026, 11, 1), 2);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var otherKey = Path.Combine(_dir, "..", Path.GetFileName(_dir) + "-other.pub");
        File.WriteAllText(otherKey, PemEncoding.WriteString("PUBLIC KEY", other.ExportSubjectPublicKeyInfo()));

        var code = await Verify("--key", otherKey);

        Assert.Equal(1, code);
        Assert.Contains("signed with key", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("which isn't one you gave", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failed_checks_are_reported_but_are_not_an_integrity_failure()
    {
        SealedDays.Write(_dir, _key, new DateOnly(2026, 11, 1), 2, failedOn: new DateOnly(2026, 11, 2));

        var code = await Verify("--key", PublicKeyFile());

        Assert.Equal(0, code);
        Assert.Contains("ok   2026-11-02  10 passed, 1 failed (supplychain.gate.hash_verified), 1 manual", _out.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("evidence", "verify")]
    [InlineData("evidence", "verify", "--dir", "/nowhere-at-all")]
    [InlineData("evidence")]
    public async Task Wrong_use_shows_how_to_use_it(params string[] args)
    {
        using var http = new HttpClient();
        Assert.Equal(2, await Cli.RunAsync(args, new DictionaryEnvironment(new Hashtable()), http, _out, _err, default));
        Assert.Contains("flock evidence verify", _err.ToString(), StringComparison.Ordinal);
    }
}

/// <summary>Writes sealed days the way flock's sealer does: an in-toto statement in a DSSE envelope, chained by digest.</summary>
internal static class SealedDays
{
    public const string PredicateType = "https://github.com/tnbozman/flock/blob/main/docs/evidence.md#governance-day-v1";

    public static void Write(string dir, ECDsa key, DateOnly first, int count, DateOnly? failedOn = null)
    {
        string? previous = null;
        for (var i = 0; i < count; i++)
        {
            var day = first.AddDays(i);
            var sealedDay = Day(key, day, previous, failed: day == failedOn ? 1 : 0);
            File.WriteAllText(Path.Combine(dir, $"{Text(day)}.dsse.json"), sealedDay.Envelope);
            previous = sealedDay.Payload;
        }
    }

    public static (string Envelope, string Payload) Day(ECDsa key, DateOnly day, string? previous, int failed)
    {
        var checks = new JsonArray();
        for (var i = 0; i < 12; i++)
        {
            var id = i == 0 ? "supplychain.gate.hash_verified" : i == 11 ? "supplychain.egress.bypass_blocked" : $"supplychain.check_{i:00}";
            var outcome = i == 11 ? "manual" : i == 0 && failed > 0 ? "fail" : "pass";
            checks.Add(new JsonObject { ["counts"] = new JsonObject(), ["id"] = id, ["observation"] = "…", ["outcome"] = outcome });
        }

        var previousDay = day.AddDays(-1);
        var predicate = new JsonObject
        {
            ["checks"] = checks,
            ["counts"] = new JsonObject { ["requestsSubmitted"] = 3 },
            ["date"] = Text(day),
            ["instance"] = "flock",
            ["policy"] = new JsonObject { ["sha256"] = "p" },
            ["previous"] = previous is null ? null : new JsonObject { ["date"] = Text(previousDay), ["sha256"] = Sha256(previous) },
            ["riskProfile"] = new JsonObject { ["sha256"] = "p" },
            ["schema"] = "flock.evidence.checks/v1",
            ["scope"] = new JsonObject { ["key"] = null, ["kind"] = "enterprise" },
            ["summary"] = new JsonObject { ["failed"] = failed, ["manual"] = 1, ["passed"] = 11 - failed },
        };
        var statement = new JsonObject
        {
            ["_type"] = "https://in-toto.io/Statement/v1",
            ["predicate"] = predicate.DeepClone(),
            ["predicateType"] = PredicateType,
            ["subject"] = new JsonArray(new JsonObject
            {
                ["digest"] = new JsonObject { ["sha256"] = Sha256(predicate.ToJsonString(Json)) },
                ["name"] = $"flock/flock/governance-day/{Text(day)}",
            }),
        };
        var payload = statement.ToJsonString(Json);
        var bytes = Encoding.UTF8.GetBytes(payload);
        var pae = Encoding.UTF8.GetBytes($"DSSEv1 28 application/vnd.in-toto+json {bytes.Length} ").Concat(bytes).ToArray();
        var keyId = Convert.ToHexStringLower(SHA256.HashData(key.ExportSubjectPublicKeyInfo()))[..16];
        var envelope = new JsonObject
        {
            ["payloadType"] = "application/vnd.in-toto+json",
            ["payload"] = Convert.ToBase64String(bytes),
            ["signatures"] = new JsonArray(new JsonObject { ["keyid"] = keyId, ["sig"] = Convert.ToBase64String(key.SignData(pae, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)) }),
        };
        return (envelope.ToJsonString(), payload);
    }

    public static string Payload(string file) =>
        Encoding.UTF8.GetString(Convert.FromBase64String(JsonNode.Parse(File.ReadAllText(file))!["payload"]!.GetValue<string>()));

    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string Text(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
