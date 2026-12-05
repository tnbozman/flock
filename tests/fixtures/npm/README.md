# npm upstream fixtures

Recorded from registry.npmjs.org on 2026-12-03, so provider tests never touch the network.

| File | Recorded from |
| --- | --- |
| `left-pad.json` | `GET /left-pad` |
| `left-pad.install-v1.json` | `GET /left-pad` with `Accept: application/vnd.npm.install-v1+json` |
| `left-pad-1.3.0.tgz` | `GET /left-pad/-/left-pad-1.3.0.tgz` |
| `types-node.json` | `GET /@types%2fnode`, trimmed to versions 22.0.0, 22.1.0 and 22.2.0 |
| `esbuild.json` | `GET /esbuild`, trimmed to 0.25.12 (published by evanw), 0.26.0 (first by GitHub Actions, with provenance) and 0.28.2; every version has a `postinstall` script |
| `package-lock.json` | Hand-written in npm 10's lockfile v3 shape: two registry packages, a nested older left-pad, a workspace link and a git dependency |
| `left-pad-1.1.3.tgz`, `left-pad-1.2.0.tgz` | `GET /left-pad/-/left-pad-<version>.tgz` (recorded 2026-12-05, for comparing versions) |
