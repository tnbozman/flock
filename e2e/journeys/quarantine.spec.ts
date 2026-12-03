import { expect, people, test } from '../support/fixtures'

// A scan of the flock quarantines at once (sprint 4): no review, no waiting for the nightly run.
test.describe('the sick pen', () => {
  test('a new severe advisory on an approved version quarantines it when a cyber lead scans', async ({ signIn, seed, upstream }) => {
    const logger = await seed.version('logger')
    await seed.inTheFlock([logger])
    await upstream.advise([logger], { severity: 'CRITICAL', cve: 'CVE-2099-0001', knownExploited: true, summary: 'Log injection runs code' })

    const cy = await signIn(people.cyberLead)
    await cy.advisories.goto()
    await cy.advisories.scan()
    await expect(cy.advisories.scanResult).toContainText('quarantined just now')
    await expect(cy.advisories.penned(logger.purl)).toBeVisible()

    const dana = await signIn(people.developer)
    await dana.overview.goto()
    await dana.overview.check(logger.purl)
    await expect(dana.overview.state).toHaveText('Quarantined')

    await dana.packages.goto()
    await dana.packages.search(logger.name)
    await expect(dana.packages.row(logger.purl)).toContainText('Quarantined')
  })

  test('only cyber leads can scan the flock', async ({ signIn }) => {
    for (const person of [people.developer, people.teamLead, people.admin]) {
      const { advisories } = await signIn(person)
      await advisories.goto()
      await expect(advisories.scanButton, person.username).toHaveCount(0)
    }
  })
})
