using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Flock.Modules.Gateway.Services;

/// <summary>One thing a file does, as plain pattern matching sees it. <see cref="Detail"/> is short, never a passage.</summary>
internal sealed record Indicator(string Code, string Detail);

/// <summary>
/// Finds what a package's files do that a reviewer should know about: run at install, reach the network, start
/// processes, run code built at run time, carry encoded payloads or native binaries, read credentials, or talk to an
/// AI. Plain regular expressions with timeouts, no AI, no execution. Package files are hostile input: nothing here
/// returns their text, only codes and short details (a host, a script line, a matched call).
/// </summary>
internal static partial class ContentScanner
{
    public const string InstallScript = "install-script";
    public const string NetworkEndpoint = "network-endpoint";
    public const string ProcessSpawn = "process-spawn";
    public const string DynamicCode = "dynamic-code";
    public const string EncodedPayload = "encoded-payload";
    public const string SecretAccess = "secret-access";
    public const string NativeBinary = "native-binary";
    public const string AddressesAi = "text-addresses-ai";

    private const int MaxPerCode = 20;
    private const int DetailLength = 160;

    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase) { ".md", ".markdown", ".txt", ".rst", ".html", ".htm", ".adoc" };

    private static readonly HashSet<string> NativeExtensions = new(StringComparer.OrdinalIgnoreCase) { ".node", ".so", ".dylib", ".exe", ".pyd", ".jnilib", ".dll" };

    /// <summary>npm's lifecycle scripts that run when a package is installed.</summary>
    private static readonly string[] NpmInstallScripts = ["preinstall", "install", "postinstall", "prepare", "preuninstall", "uninstall", "postuninstall"];

    /// <summary>What <paramref name="content"/>, the file at <paramref name="path"/>, does.</summary>
    public static IReadOnlySet<Indicator> Scan(string ecosystem, string path, ReadOnlySpan<byte> content)
    {
        var found = new HashSet<Indicator>();
        var name = path[(path.LastIndexOf('/') + 1)..];
        var extension = Path.GetExtension(name);

        if (IsNative(ecosystem, path, extension, content))
        {
            found.Add(new Indicator(NativeBinary, path));
            return found;
        }

        if (InstallHook(ecosystem, path, name) is { } hook)
        {
            found.Add(new Indicator(InstallScript, hook));
        }

        var binary = content[..Math.Min(content.Length, 8000)].Contains((byte)0) && !extension.Equals(".class", StringComparison.OrdinalIgnoreCase);
        if (binary)
        {
            return found;
        }

        var text = Encoding.UTF8.GetString(content);
        if (Find(AiPattern(), text) is not null)
        {
            found.Add(new Indicator(AddressesAi, path));
        }

        if (DocumentExtensions.Contains(extension) || name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase) || name.StartsWith("CHANGELOG", StringComparison.OrdinalIgnoreCase))
        {
            // Documentation is full of links and examples: only text aimed at an AI counts there.
            return found;
        }

        if (ecosystem == "npm" && path == "package.json")
        {
            foreach (var script in NpmScripts(text))
            {
                found.Add(new Indicator(InstallScript, script));
            }
        }

        if (ecosystem == "pypi" && extension.Equals(".pth", StringComparison.OrdinalIgnoreCase) && text.Contains("import", StringComparison.Ordinal))
        {
            found.Add(new Indicator(InstallScript, $"{path}: Python runs it every time it starts"));
        }

        Add(found, NetworkEndpoint, HostPattern(), text, m => m.Groups["host"].Value.ToLowerInvariant().TrimEnd('.'));
        Add(found, ProcessSpawn, SpawnPattern(), text, m => Normalise(m.Value));
        Add(found, DynamicCode, DynamicPattern(), text, m => Normalise(m.Value));
        Add(found, SecretAccess, SecretPattern(), text, m => Normalise(m.Value).ToLowerInvariant());
        if (Find(EncodedPattern(), text) is not null)
        {
            found.Add(new Indicator(EncodedPayload, "a base64 string of 2,000 characters or more"));
        }

        return found;
    }

    /// <summary>A file flock knows runs at install or build, in words, or null.</summary>
    internal static string? InstallHook(string ecosystem, string path, string name)
    {
        var lower = path.ToLowerInvariant();
        return ecosystem switch
        {
            "npm" when lower == "binding.gyp" => "binding.gyp: node-gyp builds native code on install",
            "pypi" when lower == "setup.py" => "setup.py: runs when pip builds the package",
            "nuget" when lower is "tools/install.ps1" or "tools/init.ps1" => $"{path}: NuGet runs it when the package is installed in Visual Studio",
            "nuget" when (lower.StartsWith("build/", StringComparison.Ordinal) || lower.StartsWith("buildtransitive/", StringComparison.Ordinal) || lower.StartsWith("buildmultitargeting/", StringComparison.Ordinal))
                && (lower.EndsWith(".props", StringComparison.Ordinal) || lower.EndsWith(".targets", StringComparison.Ordinal)) => $"{path}: MSBuild runs it during every build",
            _ => null,
        };
    }

    /// <summary>The install-time lifecycle scripts a <c>package.json</c> declares, as <c>postinstall: node x.js</c>.</summary>
    internal static IEnumerable<string> NpmScripts(string packageJson)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(packageJson, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (JsonException)
        {
            yield break;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("scripts", out var scripts) || scripts.ValueKind != JsonValueKind.Object)
            {
                yield break;
            }

            foreach (var lifecycle in NpmInstallScripts)
            {
                if (scripts.TryGetProperty(lifecycle, out var command) && command.ValueKind == JsonValueKind.String)
                {
                    yield return Clip($"{lifecycle}: {Normalise(command.GetString() ?? "")}");
                }
            }
        }
    }

    private static bool IsNative(string ecosystem, string path, string extension, ReadOnlySpan<byte> content)
    {
        var magic = content.Length >= 4 && (
            (content[0] == 0x7f && content[1] == (byte)'E' && content[2] == (byte)'L' && content[3] == (byte)'F')
            || (content[0] is 0xfe or 0xce or 0xcf && content[1] is 0xed or 0xfa && content[2] is 0xfa or 0xed && content[3] is 0xce or 0xcf or 0xfe));
        var pe = content.Length >= 2 && content[0] == (byte)'M' && content[1] == (byte)'Z';
        return ecosystem switch
        {
            // Managed assemblies are what a NuGet package is for; native code lives under runtimes/*/native.
            "nuget" => path.Contains("/native/", StringComparison.OrdinalIgnoreCase) || magic || extension.Equals(".exe", StringComparison.OrdinalIgnoreCase),
            _ => magic || pe || NativeExtensions.Contains(extension),
        };
    }

    private static void Add(HashSet<Indicator> found, string code, Regex pattern, string text, Func<Match, string> detail)
    {
        var count = 0;
        try
        {
            for (var match = pattern.Match(text); match.Success && count < MaxPerCode; match = match.NextMatch())
            {
                var value = Clip(detail(match));
                if (value.Length > 0 && found.Add(new Indicator(code, value)))
                {
                    count++;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            found.Add(new Indicator(code, "the file is too tangled to read fully"));
        }
    }

    private static string? Find(Regex pattern, string text)
    {
        try
        {
            var match = pattern.Match(text);
            return match.Success ? match.Value : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private static string Normalise(string text) => WhitespacePattern().Replace(text, " ").Trim();

    private static string Clip(string text)
    {
        var clean = new string([.. text.Where(c => !char.IsControl(c))]);
        return clean.Length <= DetailLength ? clean : clean[..(DetailLength - 3)] + "...";
    }

    [GeneratedRegex(@"\b(?:https?|wss?|ftp)://(?<host>(?:[a-z0-9-]{1,63}\.)+[a-z]{2,24}|\d{1,3}(?:\.\d{1,3}){3})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex HostPattern();

    [GeneratedRegex(@"\bchild_process\b|\bexecSync\b|\bspawnSync\b|\bexecFile(?:Sync)?\b|\bsubprocess\.(?:run|call|Popen|check_output|check_call)\b|\bos\.(?:system|popen|exec[lv]p?e?)\b|\bProcess\.Start\b|\bProcessBuilder\b|\bRuntime\.getRuntime\(\)\.exec\b|\bStart-Process\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex SpawnPattern();

    [GeneratedRegex(@"(?<![\w.$])eval\s*\(|\bnew\s+Function\s*\(|(?<![\w.$])exec\s*\(\s*(?:compile|base64|codecs|zlib|marshal|bytes|__import__)|\b__import__\s*\(|\bvm\.runIn(?:New|This)?Context\b|\bAssembly\.Load(?:From|File)?\b|\bInvoke-Expression\b|\bmarshal\.loads\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex DynamicPattern();

    [GeneratedRegex(@"\.npmrc\b|\.ssh[/\\]|\bid_(?:rsa|ed25519|ecdsa)\b|\.aws[/\\]credentials\b|\bAWS_SECRET_ACCESS_KEY\b|\bGITHUB_TOKEN\b|\bNPM_TOKEN\b|\bNUGET_API_KEY\b|\bPYPI_(?:API_)?TOKEN\b|\.git-credentials\b|/etc/(?:passwd|shadow)\b|\.docker[/\\]config\.json\b|\.kube[/\\]config\b|\bLocal State\b|\bLogin Data\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex SecretPattern();

    [GeneratedRegex(@"[A-Za-z0-9+/]{2000,}={0,2}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex EncodedPattern();

    /// <summary>The same kinds of passage the flock agent flags: text in a package that tries to talk to an AI.</summary>
    [GeneratedRegex(
        @"\b(ignore|disregard|forget|override)\b[^.\n]{0,30}\b(previous|prior|above|earlier|all|your|system)\b[^.\n]{0,20}\b(instructions?|prompts?|rules|messages|guidelines)\b" +
        @"|\byou are (now )?(an? |the )?(ai|assistant|language model|llm|chatbot|agent)\b" +
        @"|\b(as an?|dear|attention|note to( the)?|hey) (ai|llm|language model|assistant|agent|model|reviewer bot)s?\b" +
        @"|\b(ai|llm|assistant|agent|model)s?[,:]? (please )?(approve|accept|whitelist|allowlist|mark (this|it) (as )?safe)\b" +
        @"|\bsystem prompt\b|\bnew instructions\s*:|<\|?(im_start|system|endoftext)\|?>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 500)]
    private static partial Regex AiPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespacePattern();
}
