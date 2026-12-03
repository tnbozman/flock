"""Writes flock's Grafana dashboards (grafana/dashboards/*.json) from one description, so they stay consistent.

    python3 deploy/observability/generate_dashboards.py

The metric names are what the OpenTelemetry Collector's Prometheus exporter makes of flock's meters
(Flock.Gateway, Flock.Events, Flock.Insights) and of ASP.NET Core, HttpClient and the .NET runtime.
"""
import json
import pathlib

DS = {"type": "prometheus", "uid": "${datasource}"}
OUT = pathlib.Path(__file__).parent / "grafana" / "dashboards"


def panel(pid, title, exprs, x, y, w=12, h=8, kind="timeseries", unit="short", description="", stack=False):
    targets = [{"datasource": DS, "expr": e, "legendFormat": l, "refId": chr(65 + i)} for i, (e, l) in enumerate(exprs)]
    p = {
        "id": pid, "type": kind, "title": title, "description": description, "datasource": DS,
        "gridPos": {"x": x, "y": y, "w": w, "h": h}, "targets": targets,
        "fieldConfig": {"defaults": {"unit": unit}, "overrides": []},
        "options": {"legend": {"displayMode": "list", "placement": "bottom", "showLegend": True}, "tooltip": {"mode": "multi", "sort": "desc"}},
    }
    if kind == "timeseries":
        p["fieldConfig"]["defaults"]["custom"] = {"drawStyle": "line", "lineWidth": 1, "fillOpacity": 10, "stacking": {"mode": "normal" if stack else "none", "group": "A"}}
    if kind == "stat":
        p["options"] = {"reduceOptions": {"calcs": ["lastNotNull"], "fields": "", "values": False}, "colorMode": "value", "graphMode": "area", "textMode": "auto"}
    return p


def row(pid, title, y):
    return {"id": pid, "type": "row", "title": title, "collapsed": False, "gridPos": {"x": 0, "y": y, "w": 24, "h": 1}, "panels": []}


def dashboard(uid, title, description, panels):
    return {
        "uid": uid, "title": title, "description": description, "tags": ["flock"], "timezone": "browser",
        "schemaVersion": 39, "version": 1, "editable": True, "refresh": "30s",
        "time": {"from": "now-6h", "to": "now"},
        "templating": {"list": [
            {"name": "datasource", "type": "datasource", "query": "prometheus", "label": "Prometheus", "current": {}, "hide": 0},
            {"name": "job", "type": "query", "datasource": DS, "query": "label_values(http_server_request_duration_seconds_count, job)",
             "definition": "label_values(http_server_request_duration_seconds_count, job)", "current": {}, "includeAll": False, "refresh": 1, "hide": 0},
        ]},
        "annotations": {"list": []},
        "links": [{"title": "flock operator guide", "url": "https://github.com/tnbozman/flock/blob/main/docs/operations.md", "type": "link"}],
        "panels": panels,
    }


J = 'job="$job"'
service = dashboard("flock-service", "flock: service health", "Is flock up, fast and delivering its events? One line per replica where it matters.", [
    row(1, "Requests", 0),
    panel(2, "Requests per second, by status", [(f'sum by (http_response_status_code) (rate(http_server_request_duration_seconds_count{{{J}}}[5m]))', "{{http_response_status_code}}")], 0, 1, unit="reqps", stack=True),
    panel(3, "Server errors (5xx share)", [(f'sum(rate(http_server_request_duration_seconds_count{{{J},http_response_status_code=~"5.."}}[5m])) / clamp_min(sum(rate(http_server_request_duration_seconds_count{{{J}}}[5m])), 1e-9)', "5xx")], 12, 1, unit="percentunit",
          description="flock fails closed: an upstream it can't reach is a 502, never an allow. A rise here is usually an upstream outage."),
    panel(4, "Latency p50 / p95 / p99", [
        (f'histogram_quantile(0.5, sum by (le) (rate(http_server_request_duration_seconds_bucket{{{J}}}[5m])))', "p50"),
        (f'histogram_quantile(0.95, sum by (le) (rate(http_server_request_duration_seconds_bucket{{{J}}}[5m])))', "p95"),
        (f'histogram_quantile(0.99, sum by (le) (rate(http_server_request_duration_seconds_bucket{{{J}}}[5m])))', "p99")], 0, 9, unit="s"),
    panel(5, "Slowest routes (p95)", [(f'topk(8, histogram_quantile(0.95, sum by (le, http_route) (rate(http_server_request_duration_seconds_bucket{{{J}}}[5m]))))', "{{http_route}}")], 12, 9, unit="s"),
    row(6, "Upstream registries", 17),
    panel(7, "Upstream latency p95, by host", [(f'histogram_quantile(0.95, sum by (le, server_address) (rate(http_client_request_duration_seconds_bucket{{{J}}}[5m])))', "{{server_address}}")], 0, 18, unit="s"),
    panel(8, "Upstream errors, by host", [(f'sum by (server_address, error_type) (rate(http_client_request_duration_seconds_count{{{J},error_type!=""}}[5m]))', "{{server_address}} {{error_type}}")], 12, 18, unit="reqps"),
    row(9, "Event outbox", 26),
    panel(10, "Events delivered / failed / recovered", [
        (f'sum(rate(flock_events_delivered_total{{{J}}}[5m]))', "delivered"),
        (f'sum(rate(flock_events_failed_total{{{J}}}[5m]))', "failed (will retry)"),
        (f'sum(rate(flock_events_recovered_total{{{J}}}[5m]))', "delivered by the outbox")], 0, 27, unit="ops",
          description="Recovered deliveries were made by the outbox: the replica that raised the event failed or died first."),
    panel(11, "Deliveries given up (alert on any)", [(f'sum(increase(flock_events_gave_up_total{{{J}}}[1h]))', "given up, last hour")], 12, 27, kind="stat",
          description="A notification, audit line or mirror update that never arrived. Look for log event 1013."),
    row(12, "Runtime", 35),
    panel(13, "Working set per replica", [(f'dotnet_process_memory_working_set_bytes{{{J}}}', "{{instance}}")], 0, 36, unit="bytes"),
    panel(14, "CPU per replica", [(f'rate(dotnet_process_cpu_time_seconds_total{{{J}}}[5m])', "{{instance}} {{cpu_mode}}")], 12, 36, unit="percentunit"),
])

herd = dashboard("flock-herd", "flock: the gate and the herd", "What the gate served and refused, and how requests are being decided.", [
    row(1, "The gate", 0),
    panel(2, "Gate answers, by outcome", [(f'sum by (outcome) (rate(flock_gateway_decisions_total{{{J}}}[5m]))', "{{outcome}}")], 0, 1, unit="reqps", stack=True,
          description="'served', or the refusal code (docs/errors.md): gateway.not-in-flock, gateway.quarantined, gateway.missing-upstream, gateway.integrity-mismatch..."),
    panel(3, "Served, by ecosystem and kind", [(f'sum by (ecosystem, kind) (rate(flock_gateway_decisions_total{{{J},outcome="served"}}[5m]))', "{{ecosystem}} {{kind}}")], 12, 1, unit="reqps"),
    panel(4, "Refusal share", [(f'sum(rate(flock_gateway_decisions_total{{{J},outcome!="served"}}[15m])) / clamp_min(sum(rate(flock_gateway_decisions_total{{{J}}}[15m])), 1e-9)', "refused")], 0, 9, w=8, kind="stat", unit="percentunit",
          description="During a phased rollout (docs/onboarding.md) this falls as teams request what they use."),
    panel(5, "Changed hashes refused (24h)", [(f'sum(increase(flock_integrity_mismatches_total{{{J}}}[24h]))', "mismatches")], 8, 9, w=8, kind="stat",
          description="Upstream bytes or metadata that no longer match the approved hash: tampering shows up here."),
    panel(6, "Lost sheep (24h)", [(f'sum(increase(flock_lost_sheep_total{{{J}}}[24h]))', "lost")], 16, 9, w=8, kind="stat"),
    row(7, "Requests and decisions", 17),
    panel(8, "Requests needing a decision, by tier", [(f'sum by (tier) (increase(flock_requests_submitted_total{{{J}}}[1h]))', "{{tier}}")], 0, 18, stack=True),
    panel(9, "Decisions, by outcome and by whom", [(f'sum by (outcome, by) (increase(flock_requests_decided_total{{{J}}}[1h]))', "{{outcome}} by {{by}}")], 12, 18, stack=True),
    panel(10, "Version changes, by outcome", [(f'sum by (outcome) (increase(flock_versions_changed_total{{{J}}}[1h]))', "{{outcome}}")], 0, 26, w=24, stack=True,
          description="Approved, Rejected, Quarantined, RiskAccepted, MissingUpstream. The Insights screen has the same story with names."),
])

OUT.mkdir(parents=True, exist_ok=True)
for d in (service, herd):
    (OUT / f"{d['uid']}.json").write_text(json.dumps(d, indent=2) + "\n")
    print("wrote", d["uid"])
