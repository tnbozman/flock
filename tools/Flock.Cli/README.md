# flock CLI

Records a release's SBOM in [flock](https://github.com/tnbozman/flock), so flock can tell, per application, how
long fixes have been available and not taken; and lets an auditor check flock's signed daily evidence offline.

```sh
dotnet tool install --global Flock.Cli
flock sbom push --url https://flock.example.com --app APP-0042 --environment production --version 1.4.2 --file bom.json
```

In GitHub Actions the job signs in with its own OIDC token (give the job `permissions: id-token: write`); no
secret is stored. Elsewhere, put an OIDC token from your CI in `FLOCK_ID_TOKEN`, or a token in `FLOCK_TOKEN`.
See [docs/evidence.md](https://github.com/tnbozman/flock/blob/main/docs/evidence.md#recording-releases-from-ci).

## Checking sealed evidence offline

An auditor saves flock's sealed days and verifies them without trusting flock: each signature, each statement, and
the chain from each day to the one before, so a missing, replaced or edited day shows.

```sh
FLOCK_TOKEN=… flock evidence pull --url https://flock.example.com --from 2026-11-01 --to 2026-11-30 --out ./evidence
flock evidence verify --dir ./evidence --key flock-evidence.pub --from 2026-11-01 --to 2026-11-30
```

See [docs/auditing.md](https://github.com/tnbozman/flock/blob/main/docs/auditing.md).
