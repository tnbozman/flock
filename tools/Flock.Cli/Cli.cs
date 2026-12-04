using System.Collections;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Flock.Cli;

/// <summary>Where the CLI reads its environment variables, so tests can give their own.</summary>
public interface ICliEnvironment
{
    string? Get(string name);
}

/// <summary>The process's environment variables.</summary>
public sealed class ProcessEnvironment : ICliEnvironment
{
    public string? Get(string name) => Environment.GetEnvironmentVariable(name);
}

/// <summary>Environment variables from a dictionary.</summary>
public sealed class DictionaryEnvironment(IDictionary values) : ICliEnvironment
{
    public string? Get(string name) => values.Contains(name) ? values[name] as string : null;
}

/// <summary>
/// flock's command line. One command today: <c>flock sbom push</c>, which records a release's CycloneDX SBOM for an
/// application. Exit codes: 0 recorded, 1 refused or failed, 2 used wrongly.
/// </summary>
public static class Cli
{
    public const string Usage = """
        Usage: flock sbom push --app <key> --file <bom.json> [--version <release>] [--environment <env>] [--url <flock>] [--audience <aud>]

          --app          The application's key in flock (its group key, such as APP-0042).
          --file         A CycloneDX JSON SBOM (spec 1.4 to 1.6), as Syft, cdxgen or Trivy write it.
          --version      The release; defaults to the SBOM's metadata.component.version.
          --environment  Where it's deployed, such as production. May be left out when the application has one.
          --url          flock's address. Defaults to FLOCK_URL.
          --audience     The audience to ask GitHub Actions' OIDC token for. Defaults to FLOCK_AUDIENCE, then --url.

        Signs in with, in order: FLOCK_TOKEN (a bearer token), FLOCK_ID_TOKEN (an OIDC token your CI minted for
        flock), or GitHub Actions' OIDC token (the job needs permissions: id-token: write).
        """;

    public static async Task<int> RunAsync(IReadOnlyList<string> args, ICliEnvironment environment, HttpClient http, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Count < 2 || args[0] != "sbom" || args[1] != "push")
        {
            await error.WriteLineAsync(Usage);
            return 2;
        }

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 2; i < args.Count; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Count)
            {
                await error.WriteLineAsync($"Didn't understand {args[i]}.\n\n{Usage}");
                return 2;
            }

            options[args[i][2..]] = args[++i];
        }

        var url = options.GetValueOrDefault("url") ?? environment.Get("FLOCK_URL");
        if (!options.TryGetValue("app", out var app) || !options.TryGetValue("file", out var file) || string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var flock) || (flock.Scheme != Uri.UriSchemeHttps && !flock.IsLoopback))
        {
            await error.WriteLineAsync($"Give --app, --file and flock's https address (--url or FLOCK_URL).\n\n{Usage}");
            return 2;
        }

        if (!File.Exists(file))
        {
            await error.WriteLineAsync($"There's no file {file}.");
            return 2;
        }

        var token = await TokenAsync(environment, http, options.GetValueOrDefault("audience") ?? environment.Get("FLOCK_AUDIENCE") ?? flock.GetLeftPart(UriPartial.Authority), error, cancellationToken);
        if (token is null)
        {
            return 1;
        }

        var query = new List<string>();
        if (options.TryGetValue("version", out var version))
        {
            query.Add("version=" + Uri.EscapeDataString(version));
        }

        if (options.TryGetValue("environment", out var env))
        {
            query.Add("environment=" + Uri.EscapeDataString(env));
        }

        var target = new Uri(flock, $"api/v1/applications/{Uri.EscapeDataString(app)}/sboms{(query.Count > 0 ? "?" + string.Join('&', query) : string.Empty)}");
        using var request = new HttpRequestMessage(HttpMethod.Post, target)
        {
            Content = new StreamContent(File.OpenRead(file)),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.cyclonedx+json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (response.StatusCode == HttpStatusCode.Created)
        {
            using var recorded = JsonDocument.Parse(body);
            var root = recorded.RootElement;
            await output.WriteLineAsync($"Recorded {app} {root.GetProperty("version").GetString()} in {root.GetProperty("environment").GetString()}: {root.GetProperty("components").GetInt32()} components (sha256 {root.GetProperty("sha256").GetString()}).");
            return 0;
        }

        await error.WriteLineAsync($"flock didn't record the release ({(int)response.StatusCode}): {Detail(body)}");
        return 1;
    }

    /// <summary>The token to send: FLOCK_TOKEN, FLOCK_ID_TOKEN, or GitHub Actions' OIDC token for <paramref name="audience"/>.</summary>
    internal static async Task<string?> TokenAsync(ICliEnvironment environment, HttpClient http, string audience, TextWriter error, CancellationToken cancellationToken)
    {
        if (environment.Get("FLOCK_TOKEN") is { Length: > 0 } token)
        {
            return token;
        }

        if (environment.Get("FLOCK_ID_TOKEN") is { Length: > 0 } idToken)
        {
            return idToken;
        }

        var requestUrl = environment.Get("ACTIONS_ID_TOKEN_REQUEST_URL");
        var requestToken = environment.Get("ACTIONS_ID_TOKEN_REQUEST_TOKEN");
        if (string.IsNullOrEmpty(requestUrl) || string.IsNullOrEmpty(requestToken))
        {
            await error.WriteLineAsync("No credentials: set FLOCK_TOKEN or FLOCK_ID_TOKEN, or run in GitHub Actions with permissions: id-token: write.");
            return null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{requestUrl}{(requestUrl.Contains('?', StringComparison.Ordinal) ? '&' : '?')}audience={Uri.EscapeDataString(audience)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", requestToken);
        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            await error.WriteLineAsync($"GitHub Actions didn't give an OIDC token ({(int)response.StatusCode}). Does the job have permissions: id-token: write?");
            return null;
        }

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return json.RootElement.TryGetProperty("value", out var value) ? value.GetString() : null;
    }

    private static string Detail(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.TryGetProperty("detail", out var detail) ? detail.GetString() ?? body : body;
        }
        catch (JsonException)
        {
            return body.Length > 300 ? body[..300] : body;
        }
    }
}
