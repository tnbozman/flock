# Sign-in and roles

flock signs people in through an OpenID Connect provider: **Keycloak**, **Microsoft Entra ID**,
or any other standards-based provider. The web app uses the authorization code flow with PKCE,
and the API accepts the provider's access tokens. flock never sees a password.

Everything except health checks, the web app's own files and the list of sign-in options needs a
valid token. With no providers configured, nobody can sign in. A misconfigured provider stops
flock from starting rather than letting it run half-protected.

## Roles

flock has five roles for the jobs people do, plus a reader role for machines:

| Role | Who | Can |
| --- | --- | --- |
| `flock.super-admin` | Owns keys and vaults | Manage signing keys, upstream registry credentials and integration secrets; everything an admin can |
| `flock.admin` | Runs flock | Manage flock's settings: policy, providers, integrations; count the flock now (the head count) |
| `flock.team-lead` | Decides what joins | Approve or reject requests; request packages |
| `flock.cyber-lead` | Security | Record risk assessments (the vet check), decide on CVEs, release or keep versions in quarantine, scan the flock for advisories, count the flock now (the head count) |
| `flock.developer` | Builds things | Install from the flock; request packages |
| `flock.reader` | CI and service accounts | See the flock and install from it |
| `flock.evidence-collector` | A GRC platform's collector | Read the governance evidence and nothing else ([evidence.md](evidence.md#the-collector-role)) |

Every role can see the flock. Duties stay separate: a super admin or admin doesn't approve
packages or assess risk unless they also hold `flock.team-lead` or `flock.cyber-lead`. A person
can hold several roles; they add up. Personal access tokens always act as `flock.reader`, whatever
their owner holds, so a leaked token can install but never decide. An **agent token** is a personal or team
token made for an assistant: it carries no role at all, only scopes (`read`, and `request` or `note` if its maker
holds them), and no decision policy ever accepts it. See [agents.md](agents.md).

What each role allows lives in one place, `FlockPolicies.Grants` in
`Flock.Modules.Identity.Contracts`, and `GET /api/v1/me` returns the person's `permissions`
(policy names) alongside their `roles`, so the web app never guesses.

Roles come from the provider on every sign-in; flock doesn't store them. A provider grants one by
issuing a role with the same name (as a Keycloak realm or client role, or an Entra ID app role),
or through `RoleMap`, which maps any role or group value the provider sends to a flock role.
Anything not recognised grants nothing. Someone signed in without a role sees only their own profile.

### Mapping the roles in Keycloak and Entra ID

| flock role | Keycloak (realm or client role) | Entra ID app role value | Suggested group |
| --- | --- | --- | --- |
| Super admin | `flock.super-admin` | `flock.super-admin` | `flock-super-admins` |
| Admin | `flock.admin` | `flock.admin` | `flock-admins` |
| Team lead | `flock.team-lead` | `flock.team-lead` | `flock-team-leads` |
| Cyber lead | `flock.cyber-lead` | `flock.cyber-lead` | `flock-cyber` |
| Developer | `flock.developer` | `flock.developer` | `flock-developers` |
| Reader (CI) | `flock.reader` | `flock.reader` | assign to service principals |
| Evidence collector | `flock.evidence-collector` | `flock.evidence-collector` | assign to the GRC collector's service principal |

In Keycloak, the simplest setup is a group per row with the realm role attached (Groups →
*group* → Role mapping), so people get roles by joining groups. If you'd rather keep existing
group names, add a group membership mapper and map them with `RoleMap`, for example
`RoleMap:/security=flock.cyber-lead`.

In Entra ID, create one app role per row with the value shown (allowed member types: users and
groups, plus applications for `flock.reader`), then assign people or groups in Enterprise
applications. Group assignment needs Entra ID P1 or P2; on the free tier assign people directly.
If your app roles already use other values, map them, for example `RoleMap:Security.Lead=flock.cyber-lead`.

Keep the super admin role to two or three people, and require phishing-resistant MFA for it with
a Conditional Access policy (Entra ID) or a step-up flow (Keycloak).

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
people, one per role: `keeper` (super admin), `admin`, `lead` (team lead), `cyber` (cyber lead),
`dev` (developer), `reader` (reader) and `newcomer` (no role). Each person's password is the same as their username. Don't use this realm anywhere else.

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
   `flock.team-lead`, and so on), or your own values mapped with `RoleMap`.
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
needs Microsoft Entra ID P1 or P2. Provisioning people and teams to flock with SCIM ([provisioning.md](provisioning.md)) also needs P1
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
Identity__Providers__okta__RoleMap__flock-reviewers=flock.team-lead
```

## CI workload identities

A release pipeline records its SBOM in flock ([evidence.md](evidence.md#recording-releases-from-ci)) with its own
OIDC token, so no secret is stored in CI. Trust your CI's issuer as a `Workload` provider:

```sh
# GitHub Actions
Identity__Providers__github__Kind=Workload
Identity__Providers__github__Authority=https://token.actions.githubusercontent.com
Identity__Providers__github__Audiences__0=https://flock.example.com

# GitLab CI (an id_tokens entry with aud: https://flock.example.com)
Identity__Providers__gitlab__Kind=Workload
Identity__Providers__gitlab__Authority=https://gitlab.example.com
Identity__Providers__gitlab__Audiences__0=https://flock.example.com
Identity__Providers__gitlab__RepositoryClaim=project_path
Identity__Providers__gitlab__RepositoryPrefix=gitlab.example.com/
```

flock validates the token like any other (signature, issuer, audience, lifetime) and reads the repository from
`RepositoryClaim` (`repository` by default), prefixed with `RepositoryPrefix` (`github.com/` by default), so it
matches the repositories an application lists. A workload identity is never a person: it holds **no role**,
whatever the token carries, and a `RoleMap` on it stops start-up. It satisfies one policy, `flock.sbom.write`,
and Assurance lets it record releases only for applications that list its repository. It isn't offered on the
sign-in page, and SCIM provisioning ignores it.

Use the audience to keep tokens minted for flock from being replayed elsewhere, and GitHub environments with
protection rules if only some workflows may record production releases.
