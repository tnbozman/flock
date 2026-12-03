# Installing npm packages through flock

flock's gate speaks the npm registry protocol at `/npm/`, so `npm`, `pnpm` and `yarn` work
unchanged. Only approved versions appear; everything else is invisible to the resolver, and a
direct download of an unapproved version is refused with the reason.

## Developers

```sh
npm config set registry https://flock.example.com/npm/
npm config set //flock.example.com/npm/:_authToken "<token>"
```

The token is an access token from your identity provider for flock's API audience, for someone
with any flock role. Long-lived personal tokens for laptops are on the roadmap; for now, tokens
come from your identity provider.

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
