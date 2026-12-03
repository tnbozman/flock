import { createHash } from 'node:crypto'
import { env } from '../support/env'
import { downloadWithBasicToken } from '../support/flock-api'
import { expect, people, test } from '../support/fixtures'

// PyPI joins npm (sprint 6): a hashed requirements.txt is a request, the team lead decides, and
// pip installs through the gate with a personal token, seeing only what was approved.
test.describe('Python packages', () => {
  test('a developer asks for a project, a team lead approves it, and the developer is told', async ({ signIn, seed }) => {
    const [parser] = await seed.python('parser')
    const project = seed.project('data-jobs')

    const dana = await signIn(people.developer)
    await dana.requests.goto()
    await dana.requests.ask(project, 'The nightly jobs parse dates.', seed.requirements([parser!]), 'PyPI')
    await expect(dana.page).toHaveURL(/\/requests\/[0-9a-f-]{36}$/)
    await expect(dana.request.status).toHaveText('Waiting for review')
    await expect(dana.request.tier(parser!.name)).toHaveText('Amber')

    const lee = await signIn(people.teamLead)
    await lee.review.goto()
    await lee.review.approve(project, 'Fine for the nightly jobs.')

    await dana.notifications.goto()
    await expect(dana.notifications.about(`${project} is approved`)).toBeVisible()
    await dana.notifications.open(`${project} is approved`)
    await expect(dana.page).toHaveURL(/\/requests\/[0-9a-f-]{36}$/)
    await expect(dana.request.status).toHaveText('Approved')
  })

  test('pip sees only approved releases and downloads them verified, with a token as its password', async ({ seed, request }) => {
    const [approved, unapproved] = await seed.python('dates', '2.0.0', '2.1.0')
    await seed.pythonInTheFlock([approved!])
    const { token } = await (await seed.api(people.developer)).createToken(`pip ${approved!.name}`)

    const page = await downloadWithBasicToken(request, token, `/pypi/simple/${approved!.name}/`)
    expect(page.status()).toBe(200)
    const listed = await page.text()
    expect(listed).toContain(approved!.file)
    expect(listed).not.toContain(unapproved!.file)

    const wheel = await downloadWithBasicToken(request, token, `/pypi/files/${approved!.name}/2.0.0/${approved!.file}`)
    expect(wheel.status()).toBe(200)
    expect(createHash('sha256').update(await wheel.body()).digest('hex')).toBe(approved!.sha256)

    const refused = await downloadWithBasicToken(request, token, `/pypi/files/${unapproved!.name}/2.1.0/${unapproved!.file}`)
    expect(refused.status()).toBe(403)
    expect(await refused.text()).toContain('2.1.0')

    const anonymous = await request.get(`${env.flock}/pypi/simple/${approved!.name}/`)
    expect(anonymous.status()).toBe(401)
  })
})
