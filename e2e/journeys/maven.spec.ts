import { createHash } from 'node:crypto'
import { env } from '../support/env'
import { downloadWithBasicToken } from '../support/flock-api'
import { expect, people, test } from '../support/fixtures'

// Java joins the flock (sprint 9): what a Maven or Gradle build downloaded is a request, flock hashes
// every file of each version itself, the team lead decides, and mvn and Gradle then read the gate as a
// Maven repository with a personal token, seeing only what was approved, every file verified.
test.describe('Java packages', () => {
  test('a developer asks for what a Maven build downloaded, sees the files flock hashed, and a team lead approves it', async ({ signIn, seed }) => {
    const [logging] = await seed.maven('logging')
    const project = seed.project('billing-api')

    const dana = await signIn(people.developer)
    await dana.requests.goto()
    await dana.requests.ask(project, 'The billing service logs through it.', seed.mavenInventory([logging!]), 'Maven')
    await expect(dana.page).toHaveURL(/\/requests\/[0-9a-f-]{36}$/)
    await expect(dana.request.status).toHaveText('Waiting for review')
    await expect(dana.request.tier(logging!.name)).toHaveText('Amber')
    const files = dana.request.files(logging!.name)
    await expect(files).toContainText('2 files, each hashed by flock')
    await files.getByText('2 files').click()
    await expect(files).toContainText(`logging-${logging!.version}.jar`)

    const lee = await signIn(people.teamLead)
    await lee.review.goto()
    await lee.review.approve(project, 'Logging only, no build plugins.')

    await dana.request.goto(dana.request.id())
    await expect(dana.request.status).toHaveText('Approved')
  })

  test('mvn and Gradle see only approved versions and download each file verified, with a token as the password', async ({ seed, request }) => {
    const [approved, unapproved] = await seed.maven('clock', '1.0.0', '1.1.0')
    await seed.mavenInTheFlock([approved!])
    const { token } = await (await seed.api(people.developer)).createToken(`mvn ${approved!.artifact}`)
    const metadataPath = `/maven/${approved!.group.replaceAll('.', '/')}/${approved!.artifact}/maven-metadata.xml`

    const metadata = await downloadWithBasicToken(request, token, metadataPath)
    expect(metadata.status()).toBe(200)
    const listed = await metadata.text()
    expect(listed).toContain('<version>1.0.0</version>')
    expect(listed).not.toContain('1.1.0')

    const jarFile = `clock-1.0.0.jar`
    const jar = await downloadWithBasicToken(request, token, `/maven/${approved!.path(jarFile)}`)
    expect(jar.status()).toBe(200)
    expect(createHash('sha256').update(await jar.body()).digest('hex')).toBe(approved!.files[jarFile])

    const sha1 = await downloadWithBasicToken(request, token, `/maven/${approved!.path(`${jarFile}.sha1`)}`)
    expect(await sha1.text()).toBe(createHash('sha1').update(await jar.body()).digest('hex'))

    const refused = await downloadWithBasicToken(request, token, `/maven/${unapproved!.path('clock-1.1.0.jar')}`)
    expect(refused.status()).toBe(403)
    expect(await refused.text()).toContain('1.1.0')

    // mvn and Gradle send their stored credentials only when asked: a Basic challenge.
    const anonymous = await request.get(`${env.flock}${metadataPath}`)
    expect(anonymous.status()).toBe(401)
    expect(anonymous.headers()['www-authenticate']).toContain('Basic')
  })
})
