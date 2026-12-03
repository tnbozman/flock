# Sign-in and roles

flock signs people in through an OpenID Connect provider: **Keycloak**, **Microsoft Entra ID**,
or any other standards-based provider. The web app uses the authorization code flow with PKCE,
and the API accepts the provider's access tokens. flock never sees a password.

Everything except health checks, the web app's own files and the list of sign-in options needs a
valid token. With no providers configured, nobody can sign in. A misconfigured provider stops
flock from starting rather than letting it run half-protected.

## Roles

| Role | Can |
| --- | --- |
| `flock.reader` | See the flock: what's approved, penned or lost |
| `flock.requester` | Ask for new packages |
| `flock.reviewer` | Approve or reject requested versions |
| `flock.assessor` | Record a risk assessment (the vet check) |
| `flock.admin` | Manage flock's settings |

Roles come from the provider on every sign-in; flock doesn't store them. A provider grants one by
issuing a role with the same name (as a Keycloak realm or client role, or an Entra ID app role),
or through `RoleMap`, which maps any role or group value the provider sends to a flock role.
Anything not recognised grants nothing. Someone signed in without a role sees only their own profile.

## Configuring providers

Providers live under `Identity:Providers:<name>`. As environment variables, `:` becomes `__`.

| Setting | Meaning |
| --- | --- |
| `Kind` | `Keycloak`, `Entra` or `Oidc` (default) |
| `DisplayName` | Text on the sign-in button |
| `Authority` | The issuer exactly as it appears in tokens (not needed for Entra ID) |
| `MetadataAddress` | Where flock fetches keys, if not the authority (for example, inside a container network) |
| `ClientId` | The web app's public client id |
| `Audiences` | The `aud` values flock accepts |
| `Scopes` | What the web app asks for. Defaults to `openid profile email` |
| `RoleClaim` | `Oidc` only: the claim carrying roles or groups. Defaults to `roles` |
| `RoleMap:<value>` | Maps a provider role or group value to a flock role |
| `RequireHttpsMetadata` | Leave `true` outside local development |

### Keycloak

`docker compose up` starts a development realm (`deploy/keycloak/flock-realm.json`) with three
people: `shepherd` (reviewer, assessor and admin), `dev` (reader and requester) and `newcomer` (no
role). Each person's password is the same as their username. Don't use this realm anywhere else.

For your own realm, create a public client for the web app with PKCE (S256), add an audience
mapper so access tokens carry your API audience, and create realm or client roles with the flock
role names:

```sh
Identity__Providers__keycloak__Kind=Keycloak
Identity__Providers__keycloak__Authority=https://id.example.com/realms/engineering
Identity__Providers__keycloak__ClientId=flock-web
Identity__Providers__keycloak__Audiences__0=flock-api
```

flock reads realm roles, client roles for the client and audiences above, and `groups` if you add
a group membership mapper (map groups with `RoleMap`, for example `RoleMap:/platform-team`).

### Microsoft Entra ID

1. Register an application (single tenant). Under **Authentication**, add a **Single-page
   application** platform with the redirect URI `https://<flock>/auth/callback`.
2. Under **Expose an API**, set the Application ID URI to `api://<client id>` and add a scope
   named `access_as_user`.
3. In the **Manifest**, set `accessTokenAcceptedVersion` (`requestedAccessTokenVersion` in the
   newer manifest) to `2`. flock also accepts v1 tokens, but v2 is the default it expects.
4. Under **App roles**, create roles whose values are the flock role names (`flock.reader`,
   `flock.reviewer`, and so on), or your own values mapped with `RoleMap`.
5. In **Enterprise applications**, assign people to those roles.

```sh
Identity__Providers__entra__Kind=Entra
Identity__Providers__entra__TenantId=<directory (tenant) id>
Identity__Providers__entra__ClientId=<application (client) id>
```

flock derives the rest: the issuer `https://login.microsoftonline.com/<tenant>/v2.0` (and the v1
issuer `https://sts.windows.net/<tenant>/`), the audiences `<client id>` and `api://<client id>`,
and the scope `api://<client id>/access_as_user`. Set `Instance` for a sovereign cloud.

People are identified by their object id (`oid`), which is stable across every app in the tenant.

**Prefer app roles to groups.** If you emit group claims instead, map each group's object id with
`RoleMap`. A person in more than 200 groups gets no `groups` claim at all (Entra ID's "groups
overage"). flock doesn't call Microsoft Graph to fill the gap: it grants nothing from groups,
tells the person why, and logs event 4004.

**Licensing.** Signing in and assigning people directly to app roles works on the free tier.
[Assigning groups to app roles](https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/assign-user-or-group-access-portal)
needs Microsoft Entra ID P1 or P2. Provisioning users to flock with SCIM (sprint 6) also needs P1
or P2.

### Testing without an Entra ID tenant

flock's Entra ID support is tested without a tenant. `tests/Flock.Host.Tests/SignInTests.cs` signs
tokens shaped like Entra ID's (v1 and v2 issuers, `oid` and `tid`, app roles, group ids, the
overage markers) and runs them through the real host: tokens from another tenant, for another
audience, expired or forged, are rejected. `ClaimsReaderTests` pins down each provider's claim
shapes. Keycloak runs for real in CI (`deploy/e2e/sign-in.sh`).

Signing in to a real tenant is still worth doing once before relying on it. A free Microsoft Entra
ID tenant is enough for that.

### Any other OpenID Connect provider

```sh
Identity__Providers__okta__Authority=https://example.okta.com/oauth2/default
Identity__Providers__okta__ClientId=<client id>
Identity__Providers__okta__Audiences__0=api://flock
Identity__Providers__okta__RoleClaim=groups
Identity__Providers__okta__RoleMap__flock-reviewers=flock.reviewer
```
