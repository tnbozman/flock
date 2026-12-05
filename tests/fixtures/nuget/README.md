# NuGet upstream fixtures

Recorded from nuget.org's v3 API on 2026-12-03, so provider tests never touch the network.

| File | Recorded from |
| --- | --- |
| `<id>.versions.json` | `GET https://api.nuget.org/v3-flatcontainer/<id>/index.json` (PackageBaseAddress/3.0.0), trimmed to the versions below |
| `<id>.registration.json` | `GET https://api.nuget.org/v3/registration5-gz-semver2/<id>/index.json` (RegistrationsBaseUrl/3.6.0), trimmed to the same versions and catalog entry fields |
| `newtonsoft.json.registration-page.json` | Newtonsoft.Json's registration page, served separately (not inlined) as nuget.org does for packages with many versions |
| `catalog.<id>.<version>.json` | The catalog leaf each registration entry points at: `packageHash` (sha512 of the `.nupkg`), `published` and `packageEntries` (files in the package). Description and dependency groups removed |
| `microsoft.bcl.hashcode.6.0.0.nupkg` | `GET https://api.nuget.org/v3-flatcontainer/microsoft.bcl.hashcode/6.0.0/microsoft.bcl.hashcode.6.0.0.nupkg` (sha512 `k0mXL9QM...IlcnfLQ==`) |
| `packages.lock.json` | Written by `dotnet restore` (RestorePackagesWithLockFile) for Microsoft.Bcl.HashCode 6.0.0 and FluentAssertions.Json 6.1.0, plus a hand-added project reference and a second target framework with a central transitive pin |
| `microsoft.bcl.hashcode.1.1.1.nupkg` | `GET /v3-flatcontainer/microsoft.bcl.hashcode/1.1.1/microsoft.bcl.hashcode.1.1.1.nupkg`, recorded 2026-12-05 for comparing versions |

Versions kept: Microsoft.Bcl.HashCode 1.1.0, 1.1.1 and 6.0.0 (1.1.0 has no catalog leaf here, as if it were
gone); Newtonsoft.Json 10.0.3, 13.0.3 and 13.0.4; Microsoft.SourceLink.GitHub 11.0.100 (it ships MSBuild
`build/` targets, which run during every build).

A lockfile's `contentHash` is computed over the package without its signature file, so it never equals
the hash of the `.nupkg` nuget.org serves. flock records the catalog's `packageHash`, which is what the
gate can verify on download.
