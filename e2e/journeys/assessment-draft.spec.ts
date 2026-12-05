import { expect, people, test } from '../support/fixtures'

// Draft risk assessments and what changed inside a package (sprint 17). A red request wakes the flock agent, which,
// on a recorded model, drafts an assessment on the red version. The cyber lead sees what changed since the version
// already in the flock, starts from the draft, changes it, and records it as theirs. The draft decided nothing.
test.describe('a cyber lead starts from the agent’s draft', () => {
  test('a red version gets a draft; the cyber lead compares, edits and records it, and the team lead approves', async ({ signIn, seed, upstream }) => {
    const [known, risky] = await upstream.publish(seed.project('drafted'), { version: '1.0.0' }, { version: '1.1.0', scripts: { postinstall: 'node collect.js' } })
    await seed.inTheFlock([known!])
    const advisory = await upstream.advise([risky!], { severity: 'CRITICAL', fixed: '1.2.0', summary: 'Template injection in render()' })
    const project = seed.project('draft-reports')
    const pending = await seed.pendingRequest(project, [risky!])

    // The agent's draft lands on the red version. It decides nothing: the request still waits.
    const cyber = await seed.api(people.cyberLead)
    await expect
      .poll(async () => (await cyber.versionNotes(risky!.purl)).some((n) => n.agent && n.draft), { timeout: 60_000, message: "the agent's draft should arrive within a minute" })
      .toBe(true)
    expect((await cyber.detail(pending.summary.id)).summary.status).toBe('Pending')

    // The cyber lead sees what changed inside since the version already in the flock: a new install script.
    const cy = await signIn(people.cyberLead)
    await cy.request.goto(pending.summary.id)
    const changed = await cy.request.compare(risky!.name)
    await expect(changed.getByTestId('compare-summary')).toContainText('Since 1.0.0 (in the flock)')
    await expect(changed.getByTestId('compare-findings')).toContainText('install script')

    // They start from the draft, add what they checked, and record it as theirs.
    await cy.request.assessLink(risky!.name).click()
    await expect(cy.advisories.advisory(advisory)).toContainText('Template injection in render()')
    await expect(cy.advisories.drafts.first()).toContainText('Recorded draft.')
    await cy.advisories.startFromDraft('flock-agent')
    await cy.advisories.amendAndAccept('Checked: render() only sees our own templates. Upgrade to 1.2.0 this sprint.')
    await expect(cy.advisories.draftedBy(risky!.purl)).toContainText('flock-agent')
    await expect(cy.advisories.draftedBy(risky!.purl)).toContainText('changed by')

    // Now the team lead decides as usual.
    const lee = await signIn(people.teamLead)
    await lee.review.goto()
    await expect(lee.review.entry(project)).not.toContainText('Needs assessment')
    await lee.review.approve(project, 'Risk assessed by security, starting from the agent draft.')
  })
})
