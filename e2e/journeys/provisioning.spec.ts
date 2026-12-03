import { randomUUID } from 'node:crypto'
import { statusWithToken } from '../support/flock-api'
import { expect, people, test } from '../support/fixtures'
import { ScimClient } from '../support/scim'
import { uniqueName } from '../support/upstream'

// Provisioning (sprint 7): a super admin gives the identity provider a key in Keys and vaults, the
// provider's SCIM client sends its groups, and they appear as teams with working tokens. The
// identity provider here is a SCIM client shaped like Entra ID's; it provisions made-up people only.
test.describe('provisioning teams from the identity provider', () => {
  test('a group added at the identity provider appears as a team, and its token opens the gate', async ({ signIn, seed, request }) => {
    const keyName = `Entra ${randomUUID().slice(0, 8)}`
    const kai = await signIn(people.superAdmin)
    await kai.vault.goto()
    const key = await kai.vault.create(keyName)
    expect(key).toMatch(/^scim_/)
    await expect(kai.vault.endpoint).toHaveText(/\/scim\/v2$/)

    // The identity provider provisions a group and its people.
    const scim = new ScimClient(request, key)
    const team = uniqueName('Checkout')
    const ana = await scim.person(`${uniqueName('ana')}@example.com`, 'Ana Analyst', randomUUID())
    const ben = await scim.person(`${uniqueName('ben')}@example.com`, 'Ben Builder', randomUUID())
    const teamId = await scim.group(team, [ana, ben])

    // An admin sees the team and its people in Settings.
    const ari = await signIn(people.admin)
    await ari.settings.goto()
    await expect(ari.settings.provisioning).toContainText('Provisioning from keycloak')
    await expect(ari.settings.team(team)).toContainText('2 people')
    const members = await ari.settings.openTeam(team)
    await expect(members).toContainText('Ana Analyst')
    await expect(members).toContainText('Ben Builder')

    // The team's token for its CI opens the gate to what's in the flock.
    const pad = await seed.version('pad')
    await seed.inTheFlock([pad])
    const ci = await (await seed.api(people.admin)).createTeamToken(teamId, 'CI')
    expect(await statusWithToken(request, ci.token, `/npm/${pad.name}`)).toBe(200)

    // Someone turned off at the identity provider leaves the team.
    await scim.deactivate(ben)
    await ari.page.reload()
    await expect(ari.settings.team(team)).toContainText('1 person')
  })

  test('a provisioning token speaks SCIM only, and revoking it shuts SCIM', async ({ signIn, request }) => {
    const keyName = `Okta ${randomUUID().slice(0, 8)}`
    const kai = await signIn(people.superAdmin)
    await kai.vault.goto()
    const key = await kai.vault.create(keyName)
    const scim = new ScimClient(request, key)

    expect(await scim.statusOf('/Users?count=1')).toBe(200)
    expect(await statusWithToken(request, key, '/api/v1/packages')).toBe(401)
    expect(await statusWithToken(request, key, '/npm/left-pad')).toBe(401)

    await kai.vault.revoke(keyName)
    expect(await scim.statusOf('/Users?count=1')).toBe(401)
  })

  test('only super admins hold provisioning tokens', async ({ seed }) => {
    for (const person of [people.admin, people.teamLead, people.developer]) {
      expect(await (await seed.api(person)).statusOf('GET', '/api/v1/provisioning/tokens'), person.username).toBe(403)
    }
  })
})
