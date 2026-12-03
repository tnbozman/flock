import { expect, people, test } from '../support/fixtures'

// Watching the flock (sprint 6): a new advisory quarantines a version and tells the people who
// asked for it and the cyber leads; the head count finds a yanked release and tells its team.
test.describe('watching the flock', () => {
  test('a quarantine notifies the developer who asked for it and the cyber leads', async ({ signIn, seed, upstream }) => {
    const logger = await seed.version('watched')
    await seed.inTheFlock([logger])
    await upstream.advise([logger], { severity: 'CRITICAL', summary: 'Log lines run as code' })
    // The hourly watch runs the same scan; a cyber lead's scan stands in for it so the journey needn't wait.
    await (await seed.api(people.cyberLead)).scan()

    const dana = await signIn(people.developer)
    await expect(dana.shell.unreadCount).toBeVisible()
    await dana.shell.bell.click()
    await expect(dana.page).toHaveURL(/\/notifications$/)
    const quarantined = `${logger.name}@1.0.0 is quarantined`
    await expect(dana.notifications.about(quarantined)).toContainText('Installs of it are refused until a cyber lead assesses it')
    await dana.notifications.open(quarantined)
    await expect(dana.page).toHaveURL(/\/advisories\?purl=/)
    await expect(dana.advisories.checked).toContainText('Log lines run as code')

    const cy = await signIn(people.cyberLead)
    await cy.notifications.goto()
    await expect(cy.notifications.about(quarantined)).toContainText('for your role')

    const ari = await signIn(people.admin)
    await ari.notifications.goto()
    await expect(ari.notifications.about(quarantined)).toHaveCount(0)
  })

  test('the head count finds a yanked release, and the developer and team leads are told', async ({ signIn, seed, upstream }) => {
    const [release] = await seed.python('yanked', '3.0.0')
    await seed.pythonInTheFlock([release!])
    await upstream.yank(release!)

    const ari = await signIn(people.admin)
    await ari.advisories.goto()
    await ari.advisories.countTheFlock()
    await expect(ari.advisories.headCount).toContainText('by Ari Admin')
    await expect(ari.advisories.headCount).toContainText(release!.purl)

    const lost = `${release!.name}@3.0.0 is a lost sheep`
    const dana = await signIn(people.developer)
    await dana.notifications.goto()
    await expect(dana.notifications.about(lost)).toContainText('flock keeps no copies')
    await dana.notifications.open(lost)
    await expect(dana.page).toHaveURL(/\/packages\?q=/)
    await expect(dana.packages.row(release!.purl)).toContainText('Missing upstream')

    const lee = await signIn(people.teamLead)
    await lee.notifications.goto()
    await expect(lee.notifications.about(lost)).toBeVisible()

    const status = await (await seed.api(people.reader)).status(release!.purl)
    expect(status.state).toBe('MissingUpstream')
  })

  test('cyber leads and admins may count the flock; others see when it was last counted', async ({ signIn }) => {
    for (const person of [people.cyberLead, people.admin, people.superAdmin]) {
      const { advisories } = await signIn(person)
      await advisories.goto()
      await expect(advisories.countButton, person.username).toBeVisible()
    }
    for (const person of [people.developer, people.teamLead, people.reader]) {
      const { advisories } = await signIn(person)
      await advisories.goto()
      await expect(advisories.countButton, person.username).toHaveCount(0)
      await expect(advisories.watchStatus, person.username).toContainText('Every 6 hours')
    }
  })
})
