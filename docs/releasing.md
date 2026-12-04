# Releasing flock

Pushing a tag `v<major>.<minor>.<patch>` runs `.github/workflows/release.yml`, which publishes:

| What | Where | Signed |
| --- | --- | --- |
| The host image, with an SBOM and SLSA provenance | `ghcr.io/tnbozman/flock-host:<version>` and `:<major>.<minor>` | cosign keyless, plus a GitHub build attestation |
| The flock agent's image ([flock-agent.md](flock-agent.md)), with its base skills | `ghcr.io/tnbozman/flock-agent:<version>` and `:<major>.<minor>` | cosign keyless, plus a GitHub build attestation |
| The Helm chart | `oci://ghcr.io/tnbozman/charts/flock` | cosign keyless |
| The provider SDK and providers | GitHub Packages, and NuGet.org | GitHub build attestations; NuGet.org signs packages on upload |

Keyless signing uses the workflow's own GitHub identity, so there are no signing keys to keep.
[operations.md](operations.md#install-with-helm) shows how to verify the chart and the image.

## Cutting a release

1. Make sure `main` is green, including the journeys.
2. Set the chart's `version` and `appVersion` in `deploy/helm/flock/Chart.yaml` if they changed (the
   workflow packages the chart with the tag's version either way).
3. Tag and push: `git tag v1.0.0 && git push origin v1.0.0`.
4. Write the release notes on GitHub, calling out anything operators must do before upgrading.

## Publishing to NuGet.org

The SDK goes to NuGet.org by [trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing):
the workflow swaps its GitHub identity for a short-lived API key, so no key is stored. It needs, once:

1. On nuget.org, under your account's **Trusted Publishing**, a policy for repository owner
   `tnbozman`, repository `flock`, workflow file `release.yml`.
2. A repository secret `NUGET_USER` holding the nuget.org profile name (not an email address) that
   owns the policy.

Without `NUGET_USER` the workflow warns and publishes to GitHub Packages only.
