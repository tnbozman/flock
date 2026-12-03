import { expect, people, test } from '../support/fixtures'

// A team lead decides on a whole tree, and the developer sees the outcome (sprint 3).
test.describe('a team lead reviews a request', () => {
  test('approving a tree lets it into the flock, and the developer sees who decided', async ({ signIn, seed }) => {
    const chart = await seed.version('chart')
    const project = seed.project('dashboards')
    const pending = await seed.pendingRequest(project, [chart])

    const lee = await signIn(people.teamLead)
    await lee.review.goto()
    await lee.review.approve(project, 'Small and well kept.')

    const dana = await signIn(people.developer)
    await dana.request.goto(pending.summary.id)
    await expect(dana.request.status).toHaveText('Approved')
    await expect(dana.request.decision).toContainText('Approved by Lee Lead')
    await expect(dana.request.decision).toContainText('Small and well kept.')

    await dana.overview.goto()
    await dana.overview.check(chart.purl)
    await expect(dana.overview.state).toHaveText('Approved')
    await expect(dana.overview.decision).toContainText('Decided by Lee Lead')
  })

  test('rejecting with an alternative points the developer to it', async ({ signIn, seed }) => {
    const [better] = [await seed.version('dates-modern')]
    await seed.inTheFlock([better!])
    const old = await seed.version('dates-legacy')
    const project = seed.project('legacy-web')
    await seed.pendingRequest(project, [old])

    const lee = await signIn(people.teamLead)
    await lee.review.goto()
    await lee.review.reject(project, 'In maintenance mode; use the modern one.', better!.purl)

    const dana = await signIn(people.developer)
    await dana.overview.goto()
    await dana.overview.check(old.purl)
    await expect(dana.overview.state).toHaveText('Rejected')
    await expect(dana.overview.result).toContainText('In maintenance mode; use the modern one.')
    await expect(dana.overview.alternatives).toContainText(better!.purl)

    await dana.overview.alternatives.getByRole('button', { name: better!.purl }).click()
    await expect(dana.overview.result).toContainText(better!.purl)
    await expect(dana.overview.state).toHaveText('Approved')
  })

  test('a rejection needs a reason', async ({ signIn, seed }) => {
    const project = seed.project('no-reason')
    await seed.pendingRequest(project, [await seed.version('gadget')])

    const lee = await signIn(people.teamLead)
    await lee.review.goto()
    await lee.review.select(project)
    await lee.review.rejectButton.click()

    await expect(lee.review.problem).toContainText('Say why')
    await expect(lee.review.entry(project)).toBeVisible()
  })

  test("a team lead can't approve their own request: another lead has to (four eyes)", async ({ signIn, seed }) => {
    const project = seed.project('leads-own')
    await seed.pendingRequest(project, [await seed.version('helper')], people.teamLead)

    const lee = await signIn(people.teamLead)
    await lee.review.goto()
    await lee.review.select(project)

    await expect(lee.review.entry(project)).toContainText('Yours')
    await expect(lee.page.getByText('You asked for this one, so another reviewer has to decide.')).toBeVisible()
    await expect(lee.review.approveButton).toBeDisabled()
    await expect(lee.review.rejectButton).toBeDisabled()
  })
})
