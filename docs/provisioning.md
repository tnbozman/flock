# Provisioning people and teams (SCIM)

flock takes its people and teams from your identity provider over
[SCIM 2.0](https://www.rfc-editor.org/rfc/rfc7644) at `/scim/v2`. A group in Entra ID (or any SCIM
client, such as Keycloak with a SCIM extension, Okta or authentik) becomes a **team** in flock. Teams
own requests, decide them, hear about them, and hold tokens for their CI.

## Setting it up

1. A **super admin** makes a provisioning token in **Keys and vaults**. It's shown once, with the
   SCIM endpoint (`https://flock.example.com/scim/v2`). It lasts up to 730 days.
2. Tell flock which sign-in provider the people are for, unless only one is configured:
   `Identity:Scim:Provider` = `entra` (the name under `Identity:Providers`).
3. In Entra ID: **Enterprise applications** → your flock app → **Provisioning** → Automatic. Tenant
   URL is the SCIM endpoint, secret token is the provisioning token. Map `objectId` to `externalId`,
   because flock matches a provisioned person to the person who signs in by their subject. Assign the
   groups that should be teams. (Provisioning needs Entra ID P1 or P2.)

A provisioning token can only call `/scim/v2`. It can't sign in, read the API or install packages,
and no role grants SCIM access: the `flock.provision` policy needs a claim only a provisioning token
carries. Admins see how provisioning is going on the **Settings** screen.

## What flock does with what it's sent

| SCIM | flock |
| --- | --- |
| A user is created | A person, matched to whoever signs in with that `externalId` (already signed in or not) |
| A group is created or its members change | A team with those people |
| A user is set `active: false` (Entra sends `"False"`) or deleted | Their flock roles stop working at once (they see why), they leave their teams, and their personal tokens are revoked |
| A group is deleted | The team goes; its requests keep their history and its team tokens are revoked |

Roles still come from the sign-in token (app roles or mapped groups, see [identity.md](identity.md)).
Provisioning never grants a role.

Entra ID's dialect is supported: filters on `userName`, `externalId` and `displayName` with `eq`,
capitalised PATCH ops (`Replace`, `Add`, `Remove`), `members[value eq "..."]` removals, and
`excludedAttributes=members`.

## Teams in flock

- **Requests belong to a team.** Someone in one team asks for it; someone in several picks one
  (`intake.team-required`) and can't pick a team they're not in (`intake.not-in-team`).
- **Its team leads decide it.** A team lead outside the team is refused (`review.not-your-team`).
  Requests made before teams existed, or by someone in no team, are decided by any team lead.
- **Its people hear about it.** A waiting request notifies its team's leads; a quarantined or lost
  version notifies everyone in the teams that asked for it ([notifications.md](notifications.md)).
- **Team tokens** are for CI. Anyone in the team makes one under **Access tokens** (admins can too,
  through `POST /api/v1/teams/{id}/tokens`). A team token reads the flock as the team, lasts up to 90
  days, and keeps working when its maker leaves.

## Testing

Entra ID has no test tenant here, so `tests/Flock.Host.Tests/ProvisioningTests.cs` plays Entra ID's
provisioning service against the real host, and `TeamWorkflowTests.cs` runs the team workflow. The
`provisioning.spec.ts` journey does it in a browser with a SCIM client shaped like Entra ID's.
