# Provider registry

flock serves each package ecosystem through a provider built on `Flock.Providers.Sdk` and listed in the
host's `ProviderCatalog`. This page is the register of them: what each relies on upstream, the canary the
nightly run takes through it against the live registry, and where its upstream announces changes. The
weekly upstream watch reads those sources ([maintenance.md](maintenance.md)).

`Flock.Maintenance.Tests` keeps this register honest: every ecosystem the host serves must have a canary in
`tools/Flock.Maintenance/Canaries.cs` and a section here, and every canary must pass against its recorded
fixtures in every build.

## The providers

| Ecosystem | Provider | Upstream it reads | Canary (published, immutable) | Fixtures | Clients | Guide |
| --- | --- | --- | --- | --- | --- | --- |
| `npm` | `Flock.Providers.Npm` | registry.npmjs.org: packuments, tarballs | `left-pad` 1.3.0 | `tests/fixtures/npm` | npm 7+, pnpm, yarn | [npm.md](npm.md) |
| `pypi` | `Flock.Providers.PyPI` | pypi.org simple API (PEP 691 JSON), files.pythonhosted.org | `six` 1.17.0 (wheel) | `tests/fixtures/pypi` | pip, uv | [pypi.md](pypi.md) |
| `nuget` | `Flock.Providers.NuGet` | api.nuget.org v3: flat container, registrations, catalog | `Microsoft.Bcl.HashCode` 6.0.0 | `tests/fixtures/nuget` | dotnet, nuget.exe | [nuget.md](nuget.md) |
| `maven` | `Flock.Providers.Maven` | repo1.maven.org: metadata, poms, Gradle modules, jars | `org.slf4j:slf4j-api` 2.0.9 | `tests/fixtures/maven` | mvn 3.9, Gradle 8 | [maven.md](maven.md) |
| `oci` | `Flock.Providers.Oci` | Distribution API on Docker Hub, GHCR, Quay, MCR, registry.k8s.io, GCR, ECR Public; Docker Hub's token service | `docker.io/library/hello-world` by index digest | `tests/fixtures/oci` | docker, containerd, Podman, Kubernetes nodes | [oci.md](oci.md) |

The nightly contract for each canary is the gate's own path: **describe** it as intake would (its upstream
hash must still be the pinned one), show it in **metadata** filtered to the approved version, and
**download** its artifact, verifying every byte against the approved hash. Upstream drift is tracked for
the JSON answers recorded in `tests/fixtures` (npm packuments, PyPI's simple JSON, NuGet registrations and
catalog leaves): a field the live registry stops sending opens an `upstream-change` issue.

## Where upstream announces changes

The weekly upstream watch reads these. Add one when you find a better source.

### `npm`

- npm registry and CLI changes: <https://github.blog/changelog/label/npm/>
- npm CLI releases: <https://github.com/npm/cli/releases>
- Registry API documentation: <https://github.com/npm/registry/tree/main/docs>
- Provenance and attestations: <https://docs.npmjs.com/generating-provenance-statements>

### `pypi`

- PyPI blog: <https://blog.pypi.org/>
- Python packaging PEPs (simple API PEP 503, 691, 700, 740): <https://peps.python.org/topic/packaging/>
- PyPI warehouse changes: <https://github.com/pypi/warehouse/releases>
- pip releases: <https://pip.pypa.io/en/stable/news/>; uv releases: <https://github.com/astral-sh/uv/releases>

### `nuget`

- NuGet blog: <https://devblogs.microsoft.com/nuget/>
- NuGet server API reference: <https://learn.microsoft.com/nuget/api/overview>
- nuget.org announcements: <https://github.com/NuGet/Announcements/issues>
- NuGet client releases: <https://learn.microsoft.com/nuget/release-notes/>

### `maven`

- Maven Central (Sonatype) announcements: <https://central.sonatype.org/news/>
- Maven releases: <https://maven.apache.org/docs/history.html>
- Gradle releases: <https://gradle.org/releases/>

### `oci`

- OCI Distribution spec releases: <https://github.com/opencontainers/distribution-spec/releases>
- Docker Hub release notes and rate limits: <https://docs.docker.com/docker-hub/release-notes/>
- GitHub Container registry changes: <https://github.blog/changelog/label/packages/>
- containerd releases: <https://github.com/containerd/containerd/releases>

## Adding a provider

Follow CLAUDE.md ("Adding a package ecosystem"), then, so the maintenance automation covers it from its
first night:

1. Pick a canary: a small, long-published, never-yanked version, and record its upstream answers under
   `tests/fixtures/<ecosystem>/`.
2. Add it to `Canaries.All` with the hash flock approves it at, and add the recorded registry to
   `tests/Flock.Maintenance.Tests/Recorded.cs`.
3. Add a row above and its watch sources, and any JSON answers worth tracking to `UpstreamDrift.Targets`.
4. Add its real client to the nightly `installs` job (and a `deploy/e2e/<client>.sh`).
5. Implement `OpenArchiveAsync` if its packages are archives, so reviewers and the flock agent can see what changed
   inside a version ([content-diff.md](content-diff.md)), with a recorded archive under `tests/fixtures/<ecosystem>/`.
