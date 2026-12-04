# Load and soak testing

`tests/load/gate.js` is a [k6](https://k6.io) script that puts the gate under the load package
managers and CI put on it, against the same stack the journeys use (`compose.yaml` +
`compose.e2e.yaml`). `tests/load/seed.sh` sets the scene first: it publishes a package with two
versions to the upstream double, has a developer ask for 1.0.0 and a team lead approve it, and makes a
personal token.

| Scenario | Rate | Checks | p95 threshold |
| --- | --- | --- | --- |
| `metadata` | `RATE` per second | npm metadata is served, listing only the approved version | 500 ms |
| `download` | `RATE / 2` | the approved tarball downloads (flock checks it against its approved hash on the way through) | 1 s |
| `denied` | `RATE / 8` | the unapproved version is refused, every time | 300 ms |
| `status` | `RATE / 8` | the status check answers Approved | 300 ms |

Across all of them, fewer than 1% of the requests that should succeed may fail, and 99% of checks
must pass, or k6 exits non-zero.

## Running it

```sh
docker compose -f compose.yaml -f compose.e2e.yaml up -d --build
tests/load/seed.sh > load.env
docker run --rm --network host --env-file load.env -e DURATION=2m -e RATE=40 \
  -v "$PWD/tests/load:/load" grafana/k6:1.3.0 run /load/gate.js
```

For a **soak**, run for an hour or more (`DURATION=2h`) at a steady rate and watch the
**flock: service health** dashboard for memory that only grows, latency that creeps up, or outbox
events that pile up ([operations.md](operations.md#monitoring)): add `-f compose.observability.yaml`
to the stack.

The `load` workflow runs it weekly for 5 minutes at 50 requests a second, and on demand with any
duration and rate (**Actions → load → Run workflow**). k6's summary is kept as an artifact.

## Agents over MCP

`tests/load/mcp.js` puts the MCP server ([agents.md](agents.md)) under the load of many assistants asking
`check_package` at once: a stateless `tools/call` to `/mcp` at `RATE` per second (20 by default), checking the
answer is Approved, with a p95 threshold of 300 ms. It uses the same `seed.sh` scene and token:

```sh
docker run --rm --network host --env-file load.env -e DURATION=2m -e RATE=20 \
  -v "$PWD/tests/load:/load" grafana/k6:1.3.0 run /load/mcp.js
```

## What it measured

On the sandbox the sprint was built in (one replica, Postgres beside it, the upstream double on the
same machine), 60 seconds at 40 requests a second: 4,203 requests, none failed, every check passed,
and p95 was 5 ms for metadata, 6 ms for downloads, 9 ms for refusals and 6 ms for the status check.
Those numbers are flock's own overhead; in production, the upstream registry's latency adds to every
metadata request and download, because flock keeps no cache.
