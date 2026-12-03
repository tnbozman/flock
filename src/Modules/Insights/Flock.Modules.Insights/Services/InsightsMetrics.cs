using System.Diagnostics.Metrics;
using Flock.BuildingBlocks.Events;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Review.Contracts;

namespace Flock.Modules.Insights.Services;

/// <summary>
/// What happens to the flock, as counters under the <c>Flock.Insights</c> meter, for the Grafana
/// dashboards. Counted once per event, by the replica that records it.
/// </summary>
public sealed class InsightsMetrics : IDisposable
{
    public const string MeterName = "Flock.Insights";
    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _submitted;
    private readonly Counter<long> _decided;
    private readonly Counter<long> _changed;
    private readonly Counter<long> _lost;
    private readonly Counter<long> _mismatches;

    public InsightsMetrics()
    {
        _submitted = _meter.CreateCounter<long>("flock.requests.submitted", "{request}", "Requests that needed a decision.");
        _decided = _meter.CreateCounter<long>("flock.requests.decided", "{request}", "Requests decided, by outcome and by whom (person or policy).");
        _changed = _meter.CreateCounter<long>("flock.versions.changed", "{version}", "Versions whose state changed, by outcome.");
        _lost = _meter.CreateCounter<long>("flock.lost_sheep", "{version}", "Approved versions found gone upstream.");
        _mismatches = _meter.CreateCounter<long>("flock.integrity_mismatches", "{version}", "Upstream hashes that no longer matched the approved one.");
    }

    public void Observe(IIntegrationEvent data)
    {
        switch (data)
        {
            case RequestSubmitted e:
                _submitted.Add(1, new("ecosystem", e.Ecosystem), new("tier", e.Tier?.ToString().ToLowerInvariant() ?? "none"));
                break;
            case TreeApproved e:
                _decided.Add(1, new("ecosystem", e.Ecosystem), new("outcome", "approved"), new("by", e.ByPolicy ? "policy" : "person"));
                break;
            case TreeRejected e:
                _decided.Add(1, new("ecosystem", e.Ecosystem), new("outcome", "rejected"), new("by", "person"));
                break;
            case PackageVersionsChanged e:
                _changed.Add(Math.Max(e.Purls.Count, e.Names.Count), new("ecosystem", e.Ecosystem), new("outcome", e.Outcome.ToLowerInvariant()));
                break;
            case UpstreamMissing:
                _lost.Add(1);
                break;
            case IntegrityMismatch e:
                _mismatches.Add(1, new KeyValuePair<string, object?>("where", e.Where));
                break;
        }
    }

    public void Dispose() => _meter.Dispose();
}
