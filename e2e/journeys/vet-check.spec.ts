import { expect, people, test } from '../support/fixtures'

// The vet check (sprint 4): green joins on its own, red waits for a cyber lead's risk assessment.
test.describe('the vet check', () => {
  test('a clean tree in a trusted scope is green and joins the flock on its own', async ({ signIn, seed }) => {
    const ours = await seed.version('ui-kit', { trusted: true })
    const project = seed.project('storefront')
    const dana = await signIn(people.developer)

    await dana.requests.goto()
    await dana.requests.ask(project, 'Our own UI kit.', seed.lockfile(project, [ours]))

    await expect(dana.request.status).toHaveText('Approved')
    await expect(dana.request.decision).toContainText('flock policy (green tier)')
    await dana.overview.goto()
    await dana.overview.check(ours.purl)
    await expect(dana.overview.state).toHaveText('Approved')

    const lee = await signIn(people.teamLead)
    await lee.review.goto()
    await expect(lee.review.entry(project)).toHaveCount(0)
  })

  test('a red tree waits for a cyber lead; their assessment lets a team lead approve it', async ({ signIn, seed, upstream }) => {
    const risky = await seed.version('parser')
    const advisory = await upstream.advise([risky], { severity: 'CRITICAL', summary: 'Prototype pollution in parse()' })
    const project = seed.project('reports')
    const pending = await seed.pendingRequest(project, [risky])

    // The team lead can't approve it yet.
    const lee = await signIn(people.teamLead)
    await lee.review.goto()
    await expect(lee.review.entry(project)).toContainText('Needs assessment')
    await lee.review.select(project)
    await expect(lee.review.needsAssessment).toContainText('a cyber lead has to assess the risk')
    await expect(lee.review.approveButton).toBeDisabled()

    // The developer is told why it waits.
    const dana = await signIn(people.developer)
    await dana.request.goto(pending.summary.id)
    await expect(dana.request.needsAssessment).toContainText('Waiting for a cyber lead')
    await expect(dana.request.tier(risky.name)).toHaveText('Red')
    await expect(dana.request.assessLink(risky.name)).toHaveCount(0)

    // The cyber lead follows the request to the advisory and accepts the risk, for a while.
    const cy = await signIn(people.cyberLead)
    await cy.request.goto(pending.summary.id)
    await expect(cy.request.advisories(risky.name)).toContainText(advisory)
    await cy.request.assessLink(risky.name).click()
    await expect(cy.advisories.advisory(advisory)).toContainText('Prototype pollution in parse()')
    await cy.advisories.acceptRisk('Only parses our own config files, never user input; upgrade when fixed.')
    await expect(cy.advisories.advisory(advisory)).toContainText('Accepted until')

    // Now the team lead decides as usual.
    await lee.review.goto()
    await expect(lee.review.entry(project)).not.toContainText('Needs assessment')
    await lee.review.approve(project, 'Risk accepted by security.')

    await dana.request.goto(pending.summary.id)
    await expect(dana.request.status).toHaveText('Approved')
  })

  test('a trusted version that is only red for an advisory joins on its own once assessed', async ({ signIn, seed, upstream }) => {
    const ours = await seed.version('crypto-wrapper', { trusted: true })
    await upstream.advise([ours], { severity: 'HIGH' })
    const pending = await seed.pendingRequest(seed.project('vault-client'), [ours])
    expect(pending.summary.status).toBe('Pending')

    const cy = await signIn(people.cyberLead)
    await cy.advisories.goto(ours.purl)
    await cy.advisories.acceptRisk('Mitigated: the affected function is disabled in our build.')

    const dana = await signIn(people.developer)
    await dana.request.goto(pending.summary.id)
    await expect(dana.request.status).toHaveText('Approved')
    await expect(dana.request.decision).toContainText('flock policy (green tier)')
  })

  test('malware is never risk-accepted', async ({ signIn, seed, upstream }) => {
    const bad = await seed.version('stealer')
    const id = await upstream.advise([bad], { id: `MAL-2099-${Date.now() % 100000}`, summary: 'Steals npm tokens' })

    const cy = await signIn(people.cyberLead)
    await cy.advisories.goto(bad.purl)

    await expect(cy.advisories.advisory(id)).toContainText('Malware')
    await expect(cy.page.getByTestId('malware')).toContainText("Malware can't be risk-accepted")
    await expect(cy.advisories.assessForm).toHaveCount(0)
  })
})
