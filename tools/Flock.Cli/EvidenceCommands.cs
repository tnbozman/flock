using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Flock.Cli;

/// <summary>
/// <c>flock evidence pull</c> and <c>flock evidence verify</c>: what an auditor needs to hold flock's sealed days
/// and check them without trusting flock (docs/auditing.md).
/// </summary>
internal static class EvidenceCommands
{
    public const string PayloadType = "application/vnd.in-toto+json";
    public const string StatementType = "https://in-toto.io/Statement/v1";
    public const string PredicateType = "https://github.com/tnbozman/flock/blob/main/docs/evidence.md#governance-day-v1";
    private const string Suffix = ".dsse.json";

    public static async Task<int> PullAsync(Dictionary<string, string> options, ICliEnvironment environment, HttpClient http, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var flock = Cli.FlockUrl(options, environment);
        if (!options.TryGetValue("out", out var dir) || flock is null
            || (options.TryGetValue("from", out var from) && !TryDate(from, out _))
            || (options.TryGetValue("to", out var to) && !TryDate(to, out _)))
        {
            await error.WriteLineAsync($"Give --out, flock's https address (--url or FLOCK_URL), and any --from or --to as yyyy-MM-dd.\n\n{Cli.Usage}");
            return 2;
        }

        var token = await Cli.TokenAsync(environment, http, environment.Get("FLOCK_AUDIENCE") ?? flock.GetLeftPart(UriPartial.Authority), error, cancellationToken);
        if (token is null)
        {
            return 1;
        }

        var query = string.Join('&', new[] { ("from", from), ("to", to) }.Where(q => q.Item2 is not null).Select(q => $"{q.Item1}={q.Item2}"));
        var (listed, listBody) = await GetAsync(http, new Uri(flock, "api/v1/evidence/days" + (query.Length > 0 ? "?" + query : string.Empty)), token, cancellationToken);
        if (!listed)
        {
            await error.WriteLineAsync($"flock didn't list the sealed days {listBody}");
            return 1;
        }

        Directory.CreateDirectory(dir);
        var dates = JsonNode.Parse(listBody)!.AsArray().Select(d => d!["date"]!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
        int saved = 0, kept = 0;
        foreach (var date in dates)
        {
            var file = Path.Combine(dir, date + Suffix);
            if (File.Exists(file))
            {
                kept++; // a sealed day never changes; verify says whether the saved one is still good
                continue;
            }

            var (ok, envelope) = await GetAsync(http, new Uri(flock, $"api/v1/evidence/days/{date}"), token, cancellationToken);
            if (!ok)
            {
                await error.WriteLineAsync($"flock didn't give {date} {envelope}");
                return 1;
            }

            await File.WriteAllTextAsync(file, envelope, new UTF8Encoding(false), cancellationToken);
            saved++;
        }

        var (keysOk, keysBody) = await GetAsync(http, new Uri(flock, "api/v1/evidence/keys"), null, cancellationToken);
        var keyIds = new List<string>();
        if (keysOk)
        {
            foreach (var key in JsonNode.Parse(keysBody)!.AsArray())
            {
                var id = key!["keyId"]!.GetValue<string>();
                await File.WriteAllTextAsync(Path.Combine(dir, $"flock-evidence-{id}.pub"), key["publicKeyPem"]!.GetValue<string>(), cancellationToken);
                keyIds.Add(id);
            }
        }

        var period = dates.Count == 0 ? "none sealed in that period" : $"({dates[0]} to {dates[^1]})";
        await output.WriteLineAsync($"Saved {saved} sealed days {period} to {dir}{(kept > 0 ? $"; {kept} already saved" : string.Empty)}.");
        await output.WriteLineAsync(keyIds.Count > 0
            ? $"Saved the public key {string.Join(", ", keyIds.Select(k => "key " + k))}. Check its id against the key flock's owner gave you before trusting it."
            : "flock published no public key.");
        return 0;
    }

    public static async Task<int> VerifyAsync(Dictionary<string, string> options, TextWriter output, TextWriter error)
    {
        DateOnly from = default, to = default;
        if (!options.TryGetValue("dir", out var dir) || !Directory.Exists(dir) || !options.TryGetValue("key", out var keyFile) || !File.Exists(keyFile)
            || (options.TryGetValue("from", out var fromText) && !TryDate(fromText, out from))
            || (options.TryGetValue("to", out var toText) && !TryDate(toText, out to)))
        {
            await error.WriteLineAsync($"Give --dir (a folder of saved days), --key (the public key file) and any --from or --to as yyyy-MM-dd.\n\n{Cli.Usage}");
            return 2;
        }

        var keys = ReadKeys(await File.ReadAllTextAsync(keyFile));
        if (keys.Count == 0)
        {
            await error.WriteLineAsync($"{keyFile} holds no ECDSA P-256 public key in PEM.");
            return 2;
        }

        try
        {
            var days = new List<Day>();
            var problems = 0;
            foreach (var file in Directory.GetFiles(dir, "*" + Suffix).Order(StringComparer.Ordinal))
            {
                var day = Read(file, keys);
                if (day.Problem is not null)
                {
                    problems++;
                    await output.WriteLineAsync($"FAIL {day.Name}: {day.Problem}");
                    continue;
                }

                days.Add(day);
            }

            var byDate = days.GroupBy(d => d.Date).ToList();
            foreach (var twice in byDate.Where(g => g.Count() > 1))
            {
                problems++;
                await output.WriteLineAsync($"FAIL {Text(twice.Key)}: {twice.Count()} files claim this day ({string.Join(", ", twice.Select(d => d.Name))}).");
            }

            var ordered = byDate.Select(g => g.First()).OrderBy(d => d.Date).ToList();
            var first = fromText is not null ? from : ordered.FirstOrDefault()?.Date ?? default;
            var last = toText is not null ? to : ordered.LastOrDefault()?.Date ?? default;
            var have = ordered.ToDictionary(d => d.Date);
            var missing = new List<DateOnly>();
            if (ordered.Count > 0 || (fromText is not null && toText is not null))
            {
                for (var date = first; date <= last; date = date.AddDays(1))
                {
                    if (!have.TryGetValue(date, out var day))
                    {
                        missing.Add(date);
                        var next = have.GetValueOrDefault(date.AddDays(1));
                        var pointer = next?.PreviousDate == date ? $"; {Text(next.Date)} names it as the day before (sha256 {next.PreviousSha256})" : string.Empty;
                        await output.WriteLineAsync($"MISSING {Text(date)}: no sealed day{pointer}.");
                        continue;
                    }

                    var link = Link(day, have.GetValueOrDefault(date.AddDays(-1)));
                    if (link is not null)
                    {
                        problems++;
                        await output.WriteLineAsync($"FAIL {Text(date)}: {link}");
                        continue;
                    }

                    await output.WriteLineAsync($"ok   {Text(date)}  {day.Outcome}");
                }
            }

            foreach (var outside in ordered.Where(d => d.Date < first || d.Date > last))
            {
                await output.WriteLineAsync($"     {Text(outside.Date)}  outside the period asked for: not checked.");
            }

            var inPeriod = ordered.Count(d => d.Date >= first && d.Date <= last);
            if (problems == 0 && missing.Count == 0 && inPeriod > 0)
            {
                await output.WriteLineAsync($"{inPeriod} days from {Text(first)} to {Text(last)} verified: each signed by key {string.Join(", ", ordered.Select(d => d.KeyId).Distinct())}, unaltered, and chained to the day before.");
                return 0;
            }

            var summary = new List<string>();
            if (missing.Count > 0)
            {
                summary.Add($"{missing.Count} {(missing.Count == 1 ? "day" : "days")} missing");
            }

            if (problems > 0)
            {
                summary.Add($"{problems} {(problems == 1 ? "day" : "days")} failed");
            }

            if (inPeriod == 0 && missing.Count == 0)
            {
                summary.Add($"no sealed days in {dir}");
            }

            await output.WriteLineAsync($"Not verified: {string.Join(", ", summary)}.");
            return 1;
        }
        catch (IOException ex)
        {
            await error.WriteLineAsync($"Couldn't read the saved days: {ex.Message}");
            return 2;
        }
    }

    /// <summary>Why <paramref name="day"/> doesn't chain to the saved day before it, or null when it does.</summary>
    private static string? Link(Day day, Day? before)
    {
        if (day.PreviousDate is null)
        {
            // Only flock's very first sealed day (or the oldest kept, after retention) has nothing before it.
            return before is null ? null : $"names no day before it, but {Text(before.Date)} is sealed.";
        }

        if (day.PreviousDate != day.Date.AddDays(-1))
        {
            return $"names {Text(day.PreviousDate.Value)} as the day before, not {Text(day.Date.AddDays(-1))}.";
        }

        // With nothing saved before it, the first day of the period can't be linked; inside the period the gap is
        // reported as missing, with this day's pointer saying what should be there.
        return before is null || string.Equals(before.Sha256, day.PreviousSha256, StringComparison.Ordinal)
            ? null
            : $"names a different {Text(before.Date)} as the day before (sha256 {day.PreviousSha256}, but the saved one is {before.Sha256}): that day was replaced.";
    }

    private static Day Read(string file, IReadOnlyList<(string KeyId, ECDsa Key)> keys)
    {
        var name = Path.GetFileName(file)[..^Suffix.Length];
        try
        {
            var envelope = JsonNode.Parse(File.ReadAllText(file))?.AsObject();
            if (envelope?["payloadType"]?.GetValue<string>() != PayloadType || envelope["payload"]?.GetValue<string>() is not { } encoded)
            {
                return Day.Failed(name, $"isn't a DSSE envelope of an in-toto statement ({PayloadType}).");
            }

            var payload = Convert.FromBase64String(encoded);
            var signatures = envelope["signatures"]?.AsArray().Select(s => (KeyId: s?["keyid"]?.GetValue<string>(), Sig: s?["sig"]?.GetValue<string>())).ToList() ?? [];
            var pae = Pae(PayloadType, payload);
            var known = signatures.Where(s => keys.Any(k => k.KeyId == s.KeyId)).ToList();
            if (known.Count == 0)
            {
                return Day.Failed(name, $"signed with key {string.Join(", ", signatures.Select(s => s.KeyId))}, which isn't one you gave ({string.Join(", ", keys.Select(k => k.KeyId))}).");
            }

            if (!known.Any(s => s.Sig is not null && keys.First(k => k.KeyId == s.KeyId).Key.VerifyData(pae, Convert.FromBase64String(s.Sig), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)))
            {
                return Day.Failed(name, "the signature doesn't verify: the file was changed after flock signed it.");
            }

            var statement = JsonNode.Parse(payload)!.AsObject();
            var predicate = statement["predicate"] as JsonObject;
            var subject = statement["subject"]?.AsArray().FirstOrDefault();
            if (statement["_type"]?.GetValue<string>() != StatementType || statement["predicateType"]?.GetValue<string>() != PredicateType || predicate is null || subject is null)
            {
                return Day.Failed(name, "isn't a flock governance day (in-toto Statement v1 with the governance-day-v1 predicate).");
            }

            if (subject["digest"]?["sha256"]?.GetValue<string>() != Sha256(Canonical(predicate)))
            {
                return Day.Failed(name, "the statement's subject digest doesn't match its predicate.");
            }

            if (!TryDate(predicate["date"]?.GetValue<string>(), out var date) || subject["name"]?.GetValue<string>()?.EndsWith($"/governance-day/{Text(date)}", StringComparison.Ordinal) != true)
            {
                return Day.Failed(name, "the statement names no day, or a different day from its predicate.");
            }

            DateOnly? previousDate = TryDate(predicate["previous"]?["date"]?.GetValue<string>(), out var p) ? p : null;
            var checks = predicate["checks"]?.AsArray() ?? [];
            var failed = checks.Where(c => c?["outcome"]?.GetValue<string>() == "fail").Select(c => c!["id"]!.GetValue<string>()).ToList();
            var outcome = $"{Count(checks, "pass")} passed, {failed.Count} failed{(failed.Count > 0 ? $" ({string.Join(", ", failed)})" : string.Empty)}, {Count(checks, "manual")} manual";
            return new Day(name, date, Sha256(payload), previousDate, predicate["previous"]?["sha256"]?.GetValue<string>(), known[0].KeyId!, outcome, null);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or CryptographicException)
        {
            return Day.Failed(name, $"can't be read ({ex.Message}).");
        }
    }

    private static int Count(JsonArray checks, string outcome) => checks.Count(c => c?["outcome"]?.GetValue<string>() == outcome);

    /// <summary>Every ECDSA P-256 public key in the file, by flock's key id (the first 16 hex digits of the SHA-256 of its SubjectPublicKeyInfo).</summary>
    internal static List<(string KeyId, ECDsa Key)> ReadKeys(string text)
    {
        var keys = new List<(string, ECDsa)>();
        var rest = text.AsSpan();
        while (PemEncoding.TryFind(rest, out var fields))
        {
            if (rest[fields.Label].SequenceEqual("PUBLIC KEY"))
            {
                var der = Convert.FromBase64String(rest[fields.Base64Data].ToString());
                var key = ECDsa.Create();
                key.ImportSubjectPublicKeyInfo(der, out _);
                keys.Add((Convert.ToHexStringLower(SHA256.HashData(der))[..16], key));
            }

            rest = rest[fields.Location.End.Value..];
        }

        return keys;
    }

    /// <summary>DSSE's pre-authentication encoding: what flock signs.</summary>
    private static byte[] Pae(string payloadType, byte[] payload) =>
        [.. Encoding.UTF8.GetBytes($"DSSEv1 {Encoding.UTF8.GetByteCount(payloadType)} {payloadType} {payload.Length} "), .. payload];

    /// <summary>flock's canonical JSON: keys sorted by code point, no whitespace (docs/evidence.md).</summary>
    internal static string Canonical(JsonNode? node) => Sorted(node)?.ToJsonString(CanonicalOptions) ?? "null";

    private static readonly JsonSerializerOptions CanonicalOptions = new() { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Sorted)]),
        null => null,
        _ => JsonNode.Parse(node.ToJsonString()),
    };

    private static string Sha256(string text) => Sha256(Encoding.UTF8.GetBytes(text));

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<(bool Ok, string Body)> GetAsync(HttpClient http, Uri uri, string? token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return response.IsSuccessStatusCode ? (true, body) : (false, $"({(int)response.StatusCode}): {Cli.Detail(body)}");
    }

    private static bool TryDate(string? text, out DateOnly day) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    private static string Text(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed record Day(string Name, DateOnly Date, string Sha256, DateOnly? PreviousDate, string? PreviousSha256, string KeyId, string Outcome, string? Problem)
    {
        public static Day Failed(string name, string problem) => new(name, default, string.Empty, null, null, string.Empty, string.Empty, problem);
    }
}
