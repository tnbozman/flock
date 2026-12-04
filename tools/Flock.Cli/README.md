# flock CLI

Records a release's SBOM in [flock](https://github.com/tnbozman/flock), so flock can tell, per application, how
long fixes have been available and not taken.

```sh
dotnet tool install --global Flock.Cli
flock sbom push --url https://flock.example.com --app APP-0042 --environment production --version 1.4.2 --file bom.json
```

In GitHub Actions the job signs in with its own OIDC token (give the job `permissions: id-token: write`); no
secret is stored. Elsewhere, put an OIDC token from your CI in `FLOCK_ID_TOKEN`, or a token in `FLOCK_TOKEN`.
See [docs/evidence.md](https://github.com/tnbozman/flock/blob/main/docs/evidence.md#recording-releases-from-ci).
