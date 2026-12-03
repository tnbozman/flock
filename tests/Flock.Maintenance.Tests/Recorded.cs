using Flock.Tests.Fixtures;

namespace Flock.Maintenance.Tests;

/// <summary>Each ecosystem's recorded registry, standing in for the live one.</summary>
internal static class Recorded
{
    public static HttpMessageHandler For(string ecosystem) => ecosystem switch
    {
        "npm" => RecordedUpstream.Npm(),
        "pypi" => RecordedUpstream.PyPI(),
        "nuget" => RecordedUpstream.NuGet(),
        "maven" => RecordedUpstream.Maven(),
        "oci" => RecordedUpstream.Oci(),
        _ => throw new ArgumentOutOfRangeException(nameof(ecosystem), ecosystem, "No recorded upstream."),
    };

    /// <summary>Every recorded registry at once, answering by path the way the live hosts would.</summary>
    public static HttpMessageHandler All() => new FirstFound([.. new[] { "npm", "pypi", "nuget" }.Select(For)]);

    /// <summary>Asks each handler in turn and answers with the first that isn't a 404.</summary>
    private sealed class FirstFound(IReadOnlyList<HttpMessageHandler> handlers) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage? last = null;
            foreach (var handler in handlers)
            {
                using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
                last?.Dispose();
                last = await invoker.SendAsync(request, cancellationToken);
                if (last.StatusCode != System.Net.HttpStatusCode.NotFound)
                {
                    return last;
                }
            }

            return last!;
        }
    }
}
