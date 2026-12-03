# Restoring NuGet packages through flock

flock's gate speaks the [NuGet v3 protocol](https://learn.microsoft.com/en-us/nuget/api/overview) at
`/nuget/v3/index.json`, so `dotnet restore`, `nuget.exe`, Visual Studio and Rider work unchanged. The
flat container lists only approved versions that are still listed upstream; everything else is
invisible to the resolver, and a direct download of an unapproved `.nupkg` is refused with the reason.

## Developers

Make a personal access token in flock (**Access tokens** in the web app), then add flock as the only
source in `nuget.config`, with the token as the password. The username is ignored:

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="flock" value="https://flock.example.com/nuget/v3/index.json" />
  </packageSources>
  <packageSourceCredentials>
    <flock>
      <add key="Username" value="me" />
      <add key="ClearTextPassword" value="%FLOCK_TOKEN%" />
    </flock>
  </packageSourceCredentials>
</configuration>
```

NuGet only sends stored credentials after the server asks for them, so flock answers an
unauthenticated feed request with a `Basic` challenge (API paths only offer `Bearer`, so browsers
never pop up a login box). For CI, use a **team token** (below) from the pipeline's secrets.

## Asking for packages

Packages join the flock a whole tree at a time, from a `packages.lock.json`. Turn lockfiles on and
restore once against nuget.org, so flock can see the versions it doesn't have yet:

```sh
dotnet restore --use-lock-file --source https://api.nuget.org/v3/index.json
```

Then send `packages.lock.json` from **Requests** in the web app (choose **NuGet**). flock reads
every target framework's entries, once each (a package direct in any framework counts as direct);
`Project` entries are your own code and are left out. flock keeps NuGet ids in lower case, as the
flat container does: `pkg:nuget/newtonsoft.json@13.0.3`.

**Hashes.** A lockfile's `contentHash` covers the package without its signature, so it never equals
the hash of the `.nupkg` nuget.org serves. flock takes the `packageHash` (SHA-512 of the `.nupkg`)
from nuget.org's catalog when the request is made, records it at approval, and checks every download
against it. A package whose bytes change upstream is refused (`gateway.integrity-mismatch`).

**The vet check** works as for npm: OSV advisories, the known-exploited and EPSS feeds, and
**build hooks**: `build/`, `buildTransitive/` and `buildMultiTargeting/` `.props` or `.targets` files
and `tools/install.ps1` or `init.ps1`, which run code at restore or build time, are called out for
the reviewer the way npm's install scripts are.

## Configuration

```json
"Providers": {
  "nuget": {
    "PackageBaseAddress": "https://api.nuget.org/v3-flatcontainer/",
    "Registrations": "https://api.nuget.org/v3/registration5-gz-semver2/",
    "CatalogHosts": ["api.nuget.org"],
    "Timeout": "00:00:30"
  }
}
```

flock follows catalog links only to `CatalogHosts`. An upstream error is a `502`, never an allow.
`deploy/e2e/dotnet-restore.sh` proves it with the real `dotnet` CLI against nuget.org in CI.
