# Installing npm packages through flock

flock's gate speaks the npm registry protocol at `/npm/`, so `npm`, `pnpm` and `yarn` work
unchanged. Only approved versions appear; everything else is invisible to the resolver, and a
direct download of an unapproved version is refused with the reason.

## Developers

Make a personal access token in flock (**Access tokens** in the web app, or
`POST /api/v1/tokens`), then:

```sh
npm config set registry https://flock.example.com/npm/
npm config set //flock.example.com/npm/:_authToken "flock_..."
```

A personal token starts with `flock_`, can only read (install what's in the flock), lasts 1 to
90 days, and can be revoked at any time. flock stores only its SHA-256 hash, so the value is shown
once. Every token a person has is revoked when they sign in to flock without a flock role.
An access token from your identity provider for flock's API audience works too.

## Asking for packages

Packages join the flock a whole tree at a time, from a lockfile. Make the lockfile against the
public registry, so flock can see the versions it doesn't have yet:

```sh
npm install --package-lock-only --registry=https://registry.npmjs.org
```

Then send `package-lock.json` from **Requests** in the web app (lockfile version 2 or 3, from
npm 7 or later). flock reads the whole tree, checks every new version's hash upstream, and shows
what's already in the flock, what needs a reviewer, and what can't come in (quarantined, missing
upstream, or served with different bytes from the lockfile's). Links, Git and other non-registry
dependencies are listed and left out.

A reviewer approves or rejects the tree as a whole. Once it's approved, the same `npm ci` works
through flock: npm rewrites the lockfile's `registry.npmjs.org` addresses to the configured
registry. A rejection carries its reason, and often an alternative, which `npm` users see when a
download is refused and anyone can see with the status check on the Overview page.

## CI pipelines

A pipeline signs in as itself with the OAuth client credentials grant. Give its client (a
Keycloak client with a service account, or an Entra ID app registration with an app role) the
`flock.reader` role, then:

```sh
token=$(curl -s "$TOKEN_URL" -d grant_type=client_credentials \
  -d client_id="$CLIENT_ID" -d client_secret="$CLIENT_SECRET" -d scope="$SCOPE" | jq -r .access_token)
npm config set //flock.example.com/npm/:_authToken "$token"
npm ci
```

For Entra ID, `SCOPE` is `api://<flock client id>/.default`. The compose stack's Keycloak realm
has a `flock-ci` client (secret `flock-ci-secret`) for trying this locally.

## What the gate does

- **Metadata** (`/npm/<name>`): fetched from upstream on every request and filtered to approved
  versions whose upstream `dist.integrity` still matches the hash recorded at approval. Tarball
  links point back through the gate, `latest` always names an approved version, and the
  registry's signatures are left intact. If nothing is
  approved, upstream isn't asked at all.
- **Tarballs** (`/npm/<name>/-/<file>.tgz`): streamed from upstream and hashed on the way
  through. The last chunk is held back until the hash matches the approved one; if it doesn't,
  the download fails and nothing complete is ever served.
- **No cache.** Nothing is stored. If the registry is down, installs fail with 502. If a version
  is deleted upstream, it's a lost sheep: flock reports it and it has to leave the flock.
- Search, audit and publishing aren't served.

## Settings

| Setting | Default |
| --- | --- |
| `Providers:npm:Upstream` | `https://registry.npmjs.org/` |
| `Providers:npm:Timeout` | `00:00:30` |
| `Gateway:PublicBaseUrl` | Taken from the request. Set it when flock is behind a proxy |
