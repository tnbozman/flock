import { randomUUID } from 'node:crypto'
import { statusWithToken } from '../support/flock-api'
import { expect, people, test } from '../support/fixtures'

// Personal access tokens for npm (sprint 3): made in flock, shown once, revoked in flock.
test.describe('personal access tokens', () => {
  test('a developer makes a token that opens the gate, and revoking it shuts the gate', async ({ signIn, seed, request }) => {
    const pad = await seed.version('pad')
    await seed.inTheFlock([pad])
    const name = `laptop ${randomUUID().slice(0, 8)}`

    const dana = await signIn(people.developer)
    await dana.tokens.goto()
    const token = await dana.tokens.create(name)

    expect(token).toMatch(/^flock_/)
    await expect(dana.tokens.row(name)).toContainText('Active')
    await expect(dana.tokens.created).toContainText('npm config set')
    expect(await statusWithToken(request, token, `/npm/${pad.name}`)).toBe(200)

    // Shown once: after a reload only the prefix is left.
    await dana.page.reload()
    await expect(dana.tokens.created).toHaveCount(0)
    await expect(dana.tokens.row(name)).not.toContainText(token)

    await dana.tokens.revoke(name)
    expect(await statusWithToken(request, token, `/npm/${pad.name}`)).toBe(401)
  })

  test('a reader can make a token too, to install from the flock', async ({ signIn }) => {
    const rae = await signIn(people.reader)
    await rae.tokens.goto()

    expect(await rae.tokens.create(`ci ${randomUUID().slice(0, 8)}`)).toMatch(/^flock_/)
  })
})
