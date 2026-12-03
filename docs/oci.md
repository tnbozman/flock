# Pulling container images through flock

flock's gate speaks the [OCI Distribution API](https://github.com/opencontainers/distribution-spec)
at `/v2/oci/`, so `docker pull`, containerd, Podman and Kubernetes nodes pull through it unchanged.
flock approves **digests**, never tags: a tag can be moved upstream, a digest can't. Only approved
images, and the manifests and layers inside them, come through; everything else is refused with
the reason. As with every ecosystem, flock stores nothing: each pull streams from the upstream
registry and every manifest and layer is checked against its digest on the way through.

## Developers

Make a personal access token in flock (**Access tokens** in the web app) and log in with it as the
password. The username is ignored:

```sh
echo "$FLOCK_TOKEN" | docker login flock.example.com --username me --password-stdin
docker pull flock.example.com/oci/docker.io/library/nginx@sha256:<digest>
```

An image's name through flock is `flock.example.com/oci/` followed by its full name, registry first
(`docker.io/library/nginx`, `ghcr.io/acme/api`). A tag works too, but only while upstream points it at
a digest in the flock:

```sh
docker pull flock.example.com/oci/docker.io/library/nginx:1.27   # works only if 1.27 is an approved digest
```

For Kubernetes, put a team token in an image pull secret
(`kubectl create secret docker-registry flock --docker-server=flock.example.com --docker-username=ci --docker-password=flock_...`)
and pin images by digest in your manifests.

## Asking for images

Images join the flock from any text that pins them by digest: a Dockerfile, a compose file,
Kubernetes manifests, or a plain list, one image per line. Every `name@sha256:...` in it is requested.
An image named only by tag is left out and the request says so, with the command that finds its digest:

```sh
docker buildx imagetools inspect nginx:1.27    # prints the digest to pin
```

In the web app choose **Images** under **Requests**. A multi-platform image is requested by its index
digest; every platform's manifest and layers inside it then come through too.

## The vet check for images

Every requested image is scanned with [Trivy](https://trivy.dev) for advisories in the packages inside it
(the OS packages and the language packages Trivy finds). Findings go through the same tiers as any
other version ([advisories.md](advisories.md)): a severe one makes the image red, and the request
says which packages it is in and which version fixes each. If Trivy can't scan an image, nothing is
approved: the check fails closed. The hourly watch scans approved images again, so a new advisory
quarantines an image within the hour, and its fix path says what to rebuild.

flock's container image ships Trivy 0.76.2, pinned by digest (0.69.4 to 0.69.6 were a supply-chain
compromise, [GHSA-69fq-xp46-6x23](https://github.com/advisories/GHSA-69fq-xp46-6x23)). Trivy scans
the image straight from its registry by digest (`--image-src remote`); flock never pulls it to disk.

## Configuration

| Setting | Default | What |
| --- | --- | --- |
| `Providers:oci:Registries:<name>:Url` | docker.io, ghcr.io, quay.io, mcr.microsoft.com, registry.k8s.io, gcr.io, public.ecr.aws | The registries flock reads from, by the name images use for them. Add your own: `Providers__oci__Registries__registry.acme.example__Url` |
| `Providers:oci:Registries:<name>:Username` / `Password` | none | Credentials for a private registry, or to lift Docker Hub's anonymous rate limit |
| `Providers:oci:Timeout` | 30 seconds | How long to wait for a registry before answering 502 |
| `Advisories:Trivy:Command` | `trivy` | The Trivy command |
| `Advisories:Trivy:Server` | none | A Trivy server (`trivy server`) to scan with. Recommended with more than one replica: the vulnerability database is then downloaded once, not by every replica. `compose.yaml` and the Helm chart run one. Its token goes in the `TRIVY_TOKEN` environment variable, which Trivy reads itself |
| `Advisories:Trivy:ReportServer` | none | Fetch Trivy's JSON report from `{ReportServer}{name}@{digest}` instead of scanning, for teams that already scan elsewhere |
| `Advisories:Trivy:Timeout` | 5 minutes | How long one image's scan may take before the check fails closed |
| `Advisories:Trivy:Concurrency` | 2 | How many images are scanned at once |

## Keeping clusters on the flock: Kyverno

[`deploy/kyverno/require-images-from-flock.yaml`](../deploy/kyverno/require-images-from-flock.yaml) is a
sample [Kyverno](https://kyverno.io) policy: every container, init container and ephemeral container
must use an image from `flock.example.com/oci/` pinned by digest. Since flock serves only digests in
the flock, a pod that passes it runs only approved images. Change the host, apply it in `Audit`
mode first to see what it would refuse, then switch to `Enforce`. CI checks it with `kyverno test`
against the pods in `deploy/kyverno/test`.

## What the gate does

| Request | Answer |
| --- | --- |
| `GET /v2/` | 200 with a token, 401 with a Basic challenge without one (what `docker login` expects) |
| `GET`/`HEAD /v2/oci/<name>/manifests/<digest>` | The manifest, when the digest is approved or inside an approved index |
| `GET`/`HEAD /v2/oci/<name>/manifests/<tag>` | The manifest, only while the tag points at an approved digest |
| `GET /v2/oci/<name>/blobs/<digest>` | The config or layer, only when it belongs to an approved image |
| anything else (tag lists, the catalog, pushes) | 404 `UNSUPPORTED`: flock is a pull-through gate, not a registry |

A refusal carries the registry error codes clients understand (`DENIED`, `NAME_UNKNOWN`,
`MANIFEST_UNKNOWN`, `UNAVAILABLE`) with flock's reason as the message, so a client that reads it
prints why. Docker with the containerd image store (the default since Docker 29) resolves a tag with
`HEAD`, which has no body, so it can only print `not found` or `denied`; the reason is on the image in
flock, and in the error a `GET` of the same manifest returns.
