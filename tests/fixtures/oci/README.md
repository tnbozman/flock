# OCI upstream fixtures

Recorded on 2026-12-03 from Docker Hub's `library/hello-world` (through `mirror.gcr.io`, Google's
Docker Hub mirror, which serves the same digests), so provider tests never touch the network.

| File | Recorded from |
| --- | --- |
| `hello-world.index.json` | `GET /v2/library/hello-world/manifests/latest`: the OCI image index, `sha256:1e4c05b8...` |
| `hello-world.manifest-amd64.json` | `GET /v2/library/hello-world/manifests/sha256:d1a8d0a4...`: the linux/amd64 image manifest |
| `blob-e2ac70e7...` | Its config blob (577 bytes) |
| `blob-4f55086f...` | Its only layer (2,415 bytes) |
| `trivy-report.json` | Synthetic: the JSON report shape `trivy image --format json` writes (schema 2), with made-up findings |

Every file's sha256 is its digest, which is how the provider and the gate check them. `RecordedUpstream.Oci()`
also plays Docker Hub's token challenge: 401 with `WWW-Authenticate: Bearer realm=...` until the request
carries the token `https://auth.docker.io/token` hands out for `repository:library/hello-world:pull`.
