import { expect, people, test } from '../support/fixtures'

// Insights and the audit trail (sprint 10), built from the events flock raises.
test.describe('insights', () => {
  test('an admin replays a looser rule and is shown the tree a team lead turned away that it would have let in', async ({ signIn, seed }) => {
    const project = seed.project('replayed')
    await seed.rejectedRequest(project, [await seed.version('shady-widget')], 'Unmaintained, and we have our own.')

    const dana = await signIn(people.developer)
    await dana.insights.goto()
    await expect(dana.insights.submitted).toBeVisible()
    await expect(dana.insights.replayPanel).toHaveCount(0)

    const ari = await signIn(people.admin)
    await ari.insights.goto()
    await ari.insights.replay(['green', 'amber', 'red'])
    await expect(ari.insights.verdict).toContainText('a person rejected')
    await expect(ari.insights.wouldHaveLetIn).toContainText(project)
    await expect(ari.insights.wouldHaveLetIn).toContainText('Unmaintained, and we have our own.')
  })

  test('a cyber lead reads who turned a tree away in the audit trail, which developers cannot open', async ({ signIn, seed }) => {
    const project = seed.project('audited')
    const rejected = await seed.rejectedRequest(project, [await seed.version('old-thing')], 'Abandoned upstream.')

    const cy = await signIn(people.cyberLead)
    await cy.audit.goto()
    await cy.audit.about(rejected.summary.id)
    await expect(cy.audit.entry('flock.review.tree-rejected.v1')).toContainText(`${people.teamLead.displayName} rejected a npm tree: Abandoned upstream.`)
    await expect(cy.audit.entry('flock.intake.request-submitted.v1')).toContainText(project)

    const dana = await signIn(people.developer, '/audit')
    await expect(dana.denied.panel).toBeVisible()
  })
})
