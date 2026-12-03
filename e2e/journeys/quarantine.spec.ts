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

  test('a quarantined version shows its fix path: the fixed version already in the flock, and the command', async ({ signIn, seed, upstream }) => {
    const [sick, fixed] = await upstream.publish(seed.project('parser'), { version: '1.0.0' }, { version: '1.1.0' })
    // One lockfile holds one version of a package, so each joins the flock on its own request.
    await seed.inTheFlock([sick!])
    await seed.inTheFlock([fixed!])
    await upstream.advise([sick!], { severity: 'CRITICAL', fixed: '1.1.0', summary: 'Parser runs code from its input' })
    await (await seed.api(people.cyberLead)).scan()

    const dana = await signIn(people.developer)
    await dana.packages.goto()
    await dana.packages.search(sick!.name)
    await expect(dana.packages.row(sick!.purl)).toContainText('Quarantined')
    await dana.packages.openFixPath(sick!.purl)

    const fix = dana.packages.fixPath(sick!.purl)
    await expect(fix.getByTestId('fix-summary')).toContainText(`Upgrade to ${sick!.name}@1.1.0`)
    await expect(fix.getByTestId('fix-command')).toHaveText(`npm install ${sick!.name}@1.1.0`)
    await expect(fix.getByTestId('fix-standing')).toHaveText('In the flock')
    await expect(fix.getByTestId('fix-reachability')).toHaveText('Shipped directly')
  })

  test('only cyber leads can scan the flock', async ({ signIn }) => {
    for (const person of [people.developer, people.teamLead, people.admin]) {
      const { advisories } = await signIn(person)
      await advisories.goto()
      await expect(advisories.scanButton, person.username).toHaveCount(0)
    }
  })
})
