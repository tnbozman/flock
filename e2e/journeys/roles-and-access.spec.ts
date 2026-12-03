import type { Permission } from '../../web/src/api/types'
import type { Person } from '../support/people'
import { expect, people, test } from '../support/fixtures'

// Each role opens its own screens and is told, not quietly redirected, at anyone else's.
// The API refuses the same people: the browser's guard is a courtesy, the API is the gate.

const refused: { person: Person; path: string; needs: Permission }[] = [
  { person: people.developer, path: '/review', needs: 'flock.review' },
  { person: people.developer, path: '/vault', needs: 'flock.manage-secrets' },
  { person: people.cyberLead, path: '/review', needs: 'flock.review' },
  { person: people.cyberLead, path: '/requests', needs: 'flock.request' },
  { person: people.reader, path: '/requests', needs: 'flock.request' },
  { person: people.teamLead, path: '/settings', needs: 'flock.administer' },
  { person: people.admin, path: '/review', needs: 'flock.review' },
  { person: people.admin, path: '/vault', needs: 'flock.manage-secrets' },
  { person: people.superAdmin, path: '/review', needs: 'flock.review' },
  { person: people.superAdmin, path: '/requests', needs: 'flock.request' },
  { person: people.newcomer, path: '/packages', needs: 'flock.read' },
]

test.describe('access denied for the wrong role', () => {
  for (const { person, path, needs } of refused) {
    test(`${person.username} is told ${path} isn't theirs`, async ({ signIn }) => {
      const { page, denied } = await signIn(person, path)

      await expect(page).toHaveURL(/\/denied\?/)
      await expect(denied.path).toHaveText(path)
      await expect(denied.panel).toContainText(needs)
      await expect(denied.yourRoles).toContainText(person.role ?? 'none yet')
    })
  }

  const api: { person: Person; method: 'GET' | 'POST'; path: string; data?: unknown }[] = [
    { person: people.developer, method: 'GET', path: '/api/v1/review/queue' },
    { person: people.developer, method: 'POST', path: '/api/v1/advisories/scan' },
    { person: people.reader, method: 'POST', path: '/api/v1/requests', data: { ecosystem: 'npm', project: 'x', justification: 'x', lockfile: '{}' } },
    { person: people.cyberLead, method: 'GET', path: '/api/v1/review/queue' },
    { person: people.teamLead, method: 'POST', path: '/api/v1/assessments', data: { purl: 'pkg:npm/x@1.0.0', advisoryIds: ['X'], rationale: 'x'.repeat(30), days: 1 } },
    { person: people.admin, method: 'GET', path: '/api/v1/review/queue' },
    { person: people.superAdmin, method: 'GET', path: '/api/v1/review/queue' },
    { person: people.newcomer, method: 'GET', path: '/api/v1/packages' },
    { person: people.newcomer, method: 'GET', path: '/api/v1/notifications' },
    { person: people.developer, method: 'POST', path: '/api/v1/head-count' },
    { person: people.teamLead, method: 'POST', path: '/api/v1/head-count' },
    { person: people.reader, method: 'POST', path: '/api/v1/head-count' },
  ]

  test('the API refuses the same people (403)', async ({ seed }) => {
    for (const { person, method, path, data } of api) {
      const status = await (await seed.api(person)).statusOf(method, path, data)
      expect(status, `${person.username} ${method} ${path}`).toBe(403)
    }
  })
})

test.describe('settings, keys and vaults', () => {
  test('an admin runs settings but holds no keys and decides no packages', async ({ signIn }) => {
    const ari = await signIn(people.admin)

    await expect(ari.shell.navItem('Settings').getByTestId('nav-arrives')).toHaveCount(0)
    await ari.shell.open('Settings')
    await expect(ari.page).toHaveURL(/\/settings$/)
    await expect(ari.settings.autoApproveGreen).toBeVisible()
    await expect(ari.settings.provisioning).toBeVisible()
    await expect(ari.shell.navItem('Keys and vaults')).toHaveCount(0)
    await expect(ari.shell.navItem('Review')).toHaveCount(0)
  })

  test('a super admin holds the keys and runs settings, but still decides no packages', async ({ signIn }) => {
    const kai = await signIn(people.superAdmin)

    await kai.shell.open('Keys and vaults')
    await expect(kai.page).toHaveURL(/\/vault$/)
    await expect(kai.page.getByRole('heading', { name: 'Provisioning tokens' })).toBeVisible()
    await kai.shell.open('Settings')
    await expect(kai.settings.autoApproveGreen).toBeVisible()
    await expect(kai.shell.navItem('Review')).toHaveCount(0)
    await expect(kai.shell.navItem('Requests')).toHaveCount(0)
  })

  test('the API keeps the review policy for admins and provisioning tokens for super admins', async ({ seed }) => {
    for (const person of [people.teamLead, people.cyberLead, people.developer]) {
      expect(await (await seed.api(person)).statusOf('GET', '/api/v1/settings/review'), person.username).toBe(403)
    }
    expect(await (await seed.api(people.admin)).statusOf('GET', '/api/v1/settings/review')).toBe(200)
    expect(await (await seed.api(people.admin)).statusOf('GET', '/api/v1/provisioning/tokens')).toBe(403)
    expect(await (await seed.api(people.superAdmin)).statusOf('GET', '/api/v1/provisioning/tokens')).toBe(200)
  })
})

test.describe('a reader', () => {
  test('sees the flock and its advisories but asks for nothing', async ({ signIn, seed }) => {
    const known = await seed.version('known')
    await seed.inTheFlock([known])
    const rae = await signIn(people.reader)

    await rae.overview.check(known.purl)
    await expect(rae.overview.state).toHaveText('Approved')
    await expect(rae.page.getByRole('link', { name: "Ask for it with your project's lockfile." })).toHaveCount(0)

    await rae.advisories.goto(known.purl)
    await expect(rae.advisories.checked).toContainText('No advisory affects')
    await expect(rae.advisories.assessForm).toHaveCount(0)
  })
})
