import { expect, people, test } from '../support/fixtures'

// Groups and governance evidence (sprint 12): applications that Requests and Insights report by, and
// each day's checks, which a cyber lead governs and a GRC platform collects.
test.describe('groups and evidence', () => {
  test("an admin registers an application, and a developer's request and Insights report by it", async ({ signIn, seed }) => {
    const key = seed.project('app')
    const name = `Shop ${key.slice(-8)}`
    const project = seed.project('shop')

    const ari = await signIn(people.admin)
    await ari.groups.goto()
    await ari.groups.createApplication(key, name, [project], 'Critical')
    await expect(ari.groups.row(key)).toContainText('Internet-facing')
    await expect(ari.groups.row(key)).toContainText('Critical')

    const request = await seed.pendingRequest(project, [await seed.version('shop-dep')])

    const dana = await signIn(people.developer)
    await dana.request.goto(request.summary.id)
    await expect(dana.request.applications).toHaveText([name])
    await dana.insights.goto()
    await dana.insights.scopeTo(`${name} (application)`)
    await expect(dana.insights.submittedCount).toHaveText('1')
    await dana.groups.goto()
    await expect(dana.groups.row(key)).toBeVisible()
    await expect(dana.page.getByRole('button', { name: 'New group' })).toHaveCount(0)
  })

  test("a cyber lead approves the risk profile and reads today's checks, which developers cannot open", async ({ signIn }) => {
    const cy = await signIn(people.cyberLead)
    await cy.evidence.goto()
    await cy.evidence.approveRiskProfile()
    await expect(cy.evidence.profile).toContainText(`by ${people.cyberLead.displayName}`)
    await expect(cy.evidence.daySummary).toContainText('Still going')
    await expect(cy.evidence.check('supplychain.gate.decision_for_every_download')).toBeVisible()
    await expect(cy.evidence.check('supplychain.egress.bypass_blocked')).toHaveAttribute('data-outcome', 'manual')

    const dana = await signIn(people.developer, '/evidence')
    await expect(dana.denied.panel).toBeVisible()
  })
})
