import { expect, people, test } from '../support/fixtures'

// Settings (sprint 7). Changing the review policy changes it for everyone, so this file runs in a
// project of its own after every other journey (playwright.config.ts), and puts the policy back.
test.describe('the review policy', () => {
  test('an admin turns green auto-approval off, and a clean tree waits for a team lead instead', async ({ signIn, seed }) => {
    const ari = await signIn(people.admin)
    await ari.settings.goto()
    await ari.settings.setAutoApproveGreen(false)
    await expect(ari.settings.policyChanged).toContainText(`Last changed by ${people.admin.displayName}`)

    try {
      const ours = await seed.version('ui-kit', { trusted: true })
      const project = seed.project('storefront')
      const dana = await signIn(people.developer)
      await dana.requests.goto()
      await dana.requests.ask(project, 'Our own UI kit.', seed.lockfile(project, [ours]))
      await expect(dana.request.status).toHaveText('Waiting for review')
      await expect(dana.request.tier(ours.name)).toContainText('Green')

      const lee = await signIn(people.teamLead)
      await lee.review.goto()
      await expect(lee.review.entry(project)).toBeVisible()
    } finally {
      await ari.settings.setAutoApproveGreen(true)
    }
  })
})
