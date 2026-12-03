# Advisory feed fixtures

Played back by `RecordedUpstream.Advisories()` in place of the three feeds the Advisories module reads:

| Feed | Endpoint | Fixture |
| --- | --- | --- |
| OSV | `POST /v1/querybatch` | `affected.json` maps `name@version` to the advisory ids the batch answer lists |
| OSV | `GET /v1/vulns/{id}` | `vulns/{id}.json` |
| CISA KEV | `GET /sites/default/files/feeds/known_exploited_vulnerabilities.json` | `kev.json` |
| FIRST EPSS | `GET /data/v1/epss?cve=...` | `epss.json`, filtered to the CVEs asked for |

**These are synthetic.** The environment that built sprint 4 couldn't reach api.osv.dev, cisa.gov or
api.first.org, so the records were written by hand in each feed's published schema
([OSV schema 1.6](https://ossf.github.io/osv-schema/), the KEV JSON feed, the EPSS API). Their ids
(`GHSA-f1ck-…`, `MAL-2099-…`, `CVE-2099-…`) can't collide with real advisories. The one real
record is Log4Shell's KEV entry. Re-record from the live feeds when a networked run is available,
keeping the synthetic ids for the scenarios the tests rely on:

- `left-pad` 1.1.x: high severity, CVE in KEV, EPSS 0.91 (red)
- `left-pad` 0.0.9: an OpenSSF malicious-packages report (red, can't be accepted)
- `@types/node` 22.1.0: moderate, low EPSS (amber)
- `esbuild` 0.24.2: rated only by a CVSS 3.1 vector of 9.8 (critical)
- `org.slf4j:slf4j-api` 2.0.9: moderate, fixed in 2.0.16 (amber). OSV names Maven artifacts `group:artifact`; flock names them `group/artifact`, as their package URL does
