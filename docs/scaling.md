# Running many replicas

flock is stateless: every decision, request, token, notification and assessment lives in the
database, and it keeps no packages (see "No cache, on purpose" in the README). Run as many replicas of
the host as you need behind a load balancer, all pointed at one database. Nothing needs sticky
sessions: sign-in is OpenID Connect in the browser and bearer or personal tokens on every call, with
no cookies or server-side sessions, so ASP.NET Core data protection keys don't need sharing.

`ReplicaTests` in `Flock.Host.Tests` runs two replicas on one database and checks it: a version
approved through one installs through the other, a token made on one works on the other, and every
scheduled job runs on one replica at a time.

## Scheduled jobs

Every replica runs the same background workers, and each job takes a lease in the database before it
acts, so it runs once however many replicas there are:

| Job | Lease | Held for |
| --- | --- | --- |
| The hourly watch (Advisories) | `advisories.watch_leases` | 1.5 × `Advisories:WatchInterval`, renewed each round |
| Webhook deliveries (Notifications) | `notifications.webhook_leases` | 5 minutes, renewed every 10 seconds |
| The nightly head count (Gateway, kept by the Catalogue) | `catalogue.job_leases` | 20 hours, so tomorrow night any replica can claim it |

A lease is claimed with one conditional update, so two replicas can't both win. If the replica
holding a job goes away, the lease runs out and another replica takes the job over. The watch's
state (when it last ran, what it found, whether a feed is failing) is kept in the database too, so
every replica reports the same status.

The allowlist mirror isn't leased: each replica writes the packages its own decisions changed, every
commit is built from the database, and a GitHub commit is only made as a fast-forward, so replicas
never undo each other's work.

## Probes and shutdown

| Endpoint | Use as | Healthy when |
| --- | --- | --- |
| `/health/live` | liveness probe | The process answers |
| `/health/ready` | readiness probe | Every module's database answers, and the replica isn't shutting down |

On SIGTERM a replica stops being ready at once, so the load balancer drains it, and it finishes the
requests it has for up to `Host:ShutdownTimeout` (25 seconds, under Kubernetes' default 30-second
grace period). Downloads are streamed, so a very large one may be cut off at shutdown; package
managers retry.

## Configuration and the database

All settings come from configuration (environment variables in containers, such as
`ConnectionStrings__Flock`), following [twelve-factor](https://12factor.net/config) apps. Logs go to
standard output as JSON. Behind a proxy or load balancer that terminates TLS, set
`Gateway:PublicBaseUrl` so the addresses flock writes into package metadata are the public ones.

Each replica applies pending migrations at start-up, and EF Core takes a database lock while it
does, so replicas starting together don't race. With many replicas, prefer migrating once in a
release job and setting `Database:MigrateOnStartup=false` on the replicas ([migrations.md](migrations.md)).

Trivy downloads its vulnerability database into the replica's `/tmp`. With more than one replica,
run a Trivy server and set `Advisories:Trivy:Server` so it is fetched once ([oci.md](oci.md)).

## Not yet

- The last head count's result (`GET /api/v1/head-count`) is kept by the replica that ran it, so
  other replicas answer 204 until they run one. It moves to the database with the Insights module.
- Integration events are handled in the replica that raised them, inside the request. A replica
  that dies mid-request can lose a notification; an outbox for events is planned with Insights.
