# Running flock

This is the operator's guide: installing flock on Kubernetes, configuring it, watching it, and
keeping it healthy. flock is a stateless web app on one database ([scaling.md](scaling.md)); the only
other moving part is a shared Trivy server.

## Install with Helm

The chart is published with each release as a signed OCI artifact:

```sh
# Verify the chart (and, below, the image) were built by flock's release workflow
cosign verify ghcr.io/tnbozman/charts/flock:1.0.0 \
  --certificate-identity-regexp '^https://github.com/tnbozman/flock/\.github/workflows/release\.yml@refs/tags/v' \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com

kubectl create namespace flock
kubectl -n flock create secret generic flock-database \
  --from-literal=connection-string='Host=db.internal;Database=flock;Username=flock;Password=...'
helm install flock oci://ghcr.io/tnbozman/charts/flock --version 1.0.0 -n flock -f values.yaml
```

A minimal `values.yaml`:

```yaml
image:
  digest: sha256:...            # pin the digest you verified
identity:
  providers:
    entra:
      Kind: Entra
      TenantId: 00000000-0000-0000-0000-000000000000
      ClientId: 00000000-0000-0000-0000-000000000000
gateway:
  publicBaseUrl: https://flock.example.com
ingress:
  enabled: true
  className: nginx
  annotations:
    nginx.ingress.kubernetes.io/proxy-body-size: "0"
  hosts: [{ host: flock.example.com }]
  tls: [{ secretName: flock-tls, hosts: [flock.example.com] }]
metrics:
  otlpEndpoint: http://otel-collector.monitoring:4317
```

Every value is described in [`deploy/helm/flock/values.yaml`](../deploy/helm/flock/values.yaml). What
the chart runs:

| Object | What it is |
| --- | --- |
| Deployment (2 replicas by default) | flock, read-only root filesystem, non-root, all capabilities dropped |
| Job (pre-install, pre-upgrade hook) | `flock --migrate-only`: applies every module's migrations once, then the replicas start with `Database:MigrateOnStartup=false` |
| Service, Ingress | Port 80 to the replicas; TLS at the ingress |
| HorizontalPodAutoscaler, PodDisruptionBudget | Optional autoscaling on CPU; at least one replica stays up during node drains |
| Trivy server (Deployment, Service, PVC, Secret) | One shared vulnerability database for every replica, behind a token flock and Trivy share |
| NetworkPolicy (optional) | Only the ingress controller reaches flock; flock reaches DNS, the database, Trivy and HTTPS |

### Images and signatures

Images are `ghcr.io/tnbozman/flock-host:<version>` (and `:<major>.<minor>`), with an SBOM and SLSA
provenance attached, and signed keyless with cosign by the release workflow:

```sh
cosign verify ghcr.io/tnbozman/flock-host@sha256:... \
  --certificate-identity-regexp '^https://github.com/tnbozman/flock/\.github/workflows/release\.yml@refs/tags/v' \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com
gh attestation verify oci://ghcr.io/tnbozman/flock-host@sha256:... --repo tnbozman/flock
```

Admission controllers (Kyverno's `verifyImages`, Sigstore policy-controller) can enforce this in the
cluster. Running flock through flock is possible too: approve its image like any other.

## Configuration

Everything is configuration, as environment variables in the container (`Section__Key`). The chart
renders the common settings from values, and anything else goes in `env` (plain values) or `envFrom`
(Secrets). The settings each part reads are in its own guide:

| Area | Guide |
| --- | --- |
| Sign-in and roles | [identity.md](identity.md) |
| People and teams over SCIM | [provisioning.md](provisioning.md) |
| npm, PyPI, NuGet, Maven, images | [npm.md](npm.md), [pypi.md](pypi.md), [nuget.md](nuget.md), [maven.md](maven.md), [oci.md](oci.md) |
| The vet check, the watch, Trivy | [advisories.md](advisories.md), [oci.md](oci.md) |
| Webhooks and the SIEM | [notifications.md](notifications.md) |
| The allowlist mirror | [allowlist-mirror.md](allowlist-mirror.md) |
| Replicas, jobs, the outbox | [scaling.md](scaling.md) |
| Migrations | [migrations.md](migrations.md) |

Secrets (the database connection string, the mirror's GitHub token, webhook secrets) always come
from Kubernetes Secrets, never from values files.

## Monitoring

flock exports traces, metrics and logs over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set
(`metrics.otlpEndpoint` in the chart). Logs also go to standard output as JSON. Send OTLP to an
OpenTelemetry Collector, and from there to Prometheus (or any OTLP-capable backend).

`deploy/observability/` has a working set:

| File | What it is |
| --- | --- |
| `otel-collector.yaml` | A collector that receives OTLP and exposes it to Prometheus |
| `prometheus.yml`, `alerts.yml` | Scrape config and alert rules |
| `grafana/dashboards/flock-service.json` | **flock: service health**: requests, errors and latency by route, the gate's latency, upstream latency, the outbox, CPU and memory |
| `grafana/dashboards/flock-herd.json` | **flock: the gate and the herd**: the gate's decisions by ecosystem and outcome, requests and decisions, versions changing, lost sheep and integrity mismatches |
| `grafana/provisioning/` | Grafana data source and dashboard provisioning |

Try it locally with `docker compose -f compose.yaml -f compose.observability.yaml up -d --build`,
then open Grafana at <http://localhost:3000>. The dashboards are generated by
`generate_dashboards.py`; change that and re-run it rather than editing the JSON.

### Metrics

| Metric | Meaning |
| --- | --- |
| `flock.gateway.decisions` (ecosystem, kind, outcome) | Every answer the gate gave: `served`, or the refusal's error code |
| `flock.requests.submitted`, `flock.requests.decided` | Requests asked for, and decided (by outcome, and whether by policy) |
| `flock.versions.changed` | Versions joining, leaving or changing state |
| `flock.lost_sheep`, `flock.integrity_mismatches` | Versions gone upstream, and bytes that didn't match their approved hash |
| `flock.events.published`, `.delivered`, `.failed`, `.gave_up`, `.recovered` | The event outbox |
| `http.server.request.duration`, `http.client.request.duration` | ASP.NET Core's and HttpClient's own, by route and status |

### Alerts

| Alert | Fires when | What to do |
| --- | --- | --- |
| `FlockServerErrors` | Over 5% of answers are 5xx for 10 minutes | Usually an upstream registry is down; flock fails closed and answers 502. Check the `http.client` panels for which one |
| `FlockSlowGate` | The gate's p95 is over 2 seconds | Upstream is slow, or replicas are short of CPU. Check upstream latency, then scale out |
| `FlockEventsGivenUp` | The outbox gave up on an event | A notification or audit line may be missing. Find log event 1013, fix the cause, and replay the event from `events.outbox` if it matters |
| `FlockIntegrityMismatch` | Upstream bytes didn't match an approved hash | Possible tampering upstream. The gate refused it. Read the audit trail and tell the security team |

Readiness and liveness are `/health/ready` and `/health/live` ([scaling.md](scaling.md#probes-and-shutdown)).

## Backups

The database is the only state: decisions, requests, assessments, tokens, the audit trail. Back it
up with your database's usual tools (point-in-time recovery on a managed Postgres or SQL Server is
ideal) and test a restore. There are no package files to back up: flock keeps none. The Trivy
server's volume is a cache of the public vulnerability database and can be lost.

## Upgrading

1. Read the release notes for anything to do first.
2. `helm upgrade flock oci://ghcr.io/tnbozman/charts/flock --version <new> -n flock -f values.yaml`.
   The migration Job runs first; if it fails, the upgrade stops and the old replicas keep serving.
3. Replicas roll one at a time; each stops being ready on SIGTERM and drains its requests.

flock's rule is that migrations within a major version only add to the schema, so the old replicas
keep working against the migrated database while the new ones roll out.

## Runbooks

**Installs fail with 502.** flock couldn't reach the upstream registry, or it answered with
something flock couldn't read. flock has no cache, so this is the same outage developers would see
without it. Check the registry's status page and flock's egress.

**Installs fail with 404 or 403.** The version isn't in the flock, or is quarantined, gone upstream or
rejected. The error says which ([errors.md](errors.md)); `GET /api/v1/status?purl=...` says the same.
This is flock working; the developer asks for the package.

**Image requests fail the vet check.** Trivy couldn't scan: is the Trivy server up, and has it
downloaded its database (it needs `mirror.gcr.io` or `ghcr.io`)? The check fails closed.

**Sign-in fails.** Check the identity provider's address and client id, and that the provider sends
the role claims ([identity.md](identity.md)). flock never grants a role the provider didn't send.

**The head count or the watch didn't run.** Each takes a lease in the database; check the replica
logs for the job's events, and that the database is reachable from every replica.

**Notifications stopped.** Check the `flock.events.*` metrics: a growing `failed` means a handler is
failing (its log event says why). Webhook deliveries are retried on their own schedule and logged
when they give up ([notifications.md](notifications.md)).
