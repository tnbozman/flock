import { expect, people, test } from '../support/fixtures'

// Products (sprint 13): each release's SBOM is recorded against its application, and everyone sees how long fixes
// have been available and not taken, against the risk profile's patch windows. CI records releases with its own
// workload identity (covered by the API tests); here an admin records one by hand, as the Groups screen allows.
test.describe('products', () => {
  test('an admin records a release, and everyone sees the fix it has yet to take and its window', async ({ signIn, seed, upstream }) => {
    const dependency = await seed.version('payments-dep')
    const advisory = await upstream.advise([dependency], { severity: 'MODERATE', fixed: '9.9.9', summary: 'Prototype pollution in the payments dependency' })
    await seed.inTheFlock([dependency])
    const key = seed.project('app')
    const name = `Payments ${key.slice(-8)}`

    const ari = await signIn(people.admin)
    await ari.groups.goto()
    await ari.groups.createApplication(key, name, [seed.project('payments')])
    await ari.groups.open(key)
    await expect(ari.groups.status(key)).toContainText('No release SBOM yet')
    await ari.groups.recordRelease(key, '1.0.0', {
      bomFormat: 'CycloneDX',
      specVersion: '1.6',
      metadata: { component: { type: 'application', name } },
      components: [{ type: 'library', name: dependency.name, version: dependency.version, purl: dependency.purl }],
    })

    const finding = ari.groups.finding(key, `${dependency.name}@${dependency.version}`)
    await expect(finding).toHaveAttribute('data-state', 'in-window')
    await expect(finding).toContainText(advisory)
    await expect(finding).toContainText('9.9.9')
    await expect(ari.groups.check(key, 'supplychain.app.components_approved')).toContainText('pass')
    await expect(ari.groups.check(key, 'supplychain.app.fixes_in_window')).toContainText('pass')

    // A developer reads the same, and can't record releases.
    const dana = await signIn(people.developer)
    await dana.groups.goto()
    await dana.groups.open(key)
    await expect(dana.groups.finding(key, `${dependency.name}@${dependency.version}`)).toHaveAttribute('data-state', 'in-window')
    await expect(dana.groups.status(key).getByRole('button', { name: 'Record a release' })).toHaveCount(0)
  })
})

// The committee and board report (sprint 14): one line per product, and how each check held across the period.
test.describe('board report', () => {
  test('a cyber lead reports on an application for the board: its fixes, and what each check leaves to people', async ({ signIn, seed, upstream }) => {
    const dependency = await seed.version('report-dep')
    await upstream.advise([dependency], { severity: 'MODERATE', fixed: '9.9.9', summary: 'Prototype pollution in the reported dependency' })
    await seed.inTheFlock([dependency])
    const key = seed.project('app')
    const name = `Ledger ${key.slice(-8)}`

    const ari = await signIn(people.admin)
    await ari.groups.goto()
    await ari.groups.createApplication(key, name, [seed.project('ledger')])
    await ari.groups.open(key)
    await ari.groups.recordRelease(key, '1.0.0', {
      bomFormat: 'CycloneDX',
      specVersion: '1.6',
      metadata: { component: { type: 'application', name } },
      components: [{ type: 'library', name: dependency.name, version: dependency.version, purl: dependency.purl }],
    })

    const cy = await signIn(people.cyberLead)
    await cy.evidence.goto()
    await cy.evidence.openReport()
    await cy.evidence.reportFor(name)
    const line = cy.evidence.report.product(key)
    await expect(line).toContainText(name)
    await expect(line).toContainText('Within window')
    await expect(cy.evidence.report.portfolio).toContainText('1 of 1 applications')
    await expect(cy.evidence.report.check('supplychain.egress.bypass_blocked')).toContainText('Leaves to people')
  })
})
