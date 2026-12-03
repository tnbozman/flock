import { expect, people, test } from '../support/fixtures'

// A developer asks for a project's packages by handing flock its lockfile (sprint 3).
test.describe('a developer asks for packages', () => {
  test('a lockfile becomes a request that waits for a team lead', async ({ signIn, seed }) => {
    const widget = await seed.version('widget')
    const project = seed.project('payments-web')
    const dana = await signIn(people.developer)

    await dana.requests.goto()
    await dana.requests.ask(project, 'Payments needs a widget.', seed.lockfile(project, [widget]))

    await expect(dana.page).toHaveURL(/\/requests\/[0-9a-f-]{36}$/)
    await expect(dana.request.heading(project)).toBeVisible()
    await expect(dana.request.status).toHaveText('Waiting for review')
    await expect(dana.request.tier(widget.name)).toHaveText('Amber')
    await expect(dana.request.signals(widget.name)).toContainText('New to the flock')

    await dana.requests.goto()
    await expect(dana.requests.item(project)).toContainText('Waiting for review')

    const queue = await (await seed.api(people.teamLead)).statusOf('GET', '/api/v1/review/queue')
    expect(queue).toBe(200)
  })

  test("a file that isn't a lockfile is turned away with what to do instead", async ({ signIn, seed }) => {
    const dana = await signIn(people.developer)

    await dana.requests.goto()
    await dana.requests.ask(seed.project('broken'), 'This is not a lockfile.', '{ "name": "only a package.json" }')

    await expect(dana.requests.problem).toContainText('package-lock.json')
    await expect(dana.page).toHaveURL(/\/requests$/)
  })

  test('install scripts are called out for the reviewer', async ({ signIn, seed }) => {
    const native = await seed.version('native', { scripts: { postinstall: 'node build.js' } })
    const pending = await seed.pendingRequest(seed.project('native-app'), [native])
    const dana = await signIn(people.developer)

    await dana.request.goto(pending.summary.id)

    await expect(dana.request.signals(native.name)).toContainText('Runs code when installed: postinstall: node build.js')
  })
})
