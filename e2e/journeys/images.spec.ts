import { env } from '../support/env'
import { downloadWithBasicToken } from '../support/flock-api'
import { expect, people, test } from '../support/fixtures'

// Container images (sprint 8): an image pinned by digest is a request like any other, Trivy scans it,
// and docker pulls through flock only the digests in the flock, or a tag that points at one.
test.describe('container images', () => {
  test('a developer asks for an image by digest, and a team lead lets it into the flock', async ({ signIn, seed }) => {
    const [app] = await seed.images('app', { tags: ['1.0'] })
    const project = seed.project('payments-api')

    const dana = await signIn(people.developer)
    await dana.requests.goto()
    await dana.requests.ask(project, 'The payments API runs on this base image.', seed.dockerfile([app!]), 'Images')
    await expect(dana.page).toHaveURL(/\/requests\/[0-9a-f-]{36}$/)
    await expect(dana.request.status).toHaveText('Waiting for review')
    await expect(dana.request.tier(app!.name)).toHaveText('Amber')

    const lee = await signIn(people.teamLead)
    await lee.review.goto()
    await lee.review.approve(project, 'Our standard base image.')

    await dana.request.goto(dana.request.id())
    await expect(dana.request.status).toHaveText('Approved')
    await dana.packages.goto()
    await dana.packages.search(app!.name)
    await expect(dana.packages.row(app!.purl)).toContainText('Approved')
  })

  test('docker pulls an approved digest, and a digest or tag outside the flock is denied', async ({ seed, request }) => {
    const [approved, other] = await seed.images('base', { tags: ['1.0', 'stable'] }, { tags: ['2.0'] })
    await seed.imagesInTheFlock([approved!])
    const { token } = await (await seed.api(people.developer)).createToken(`docker ${approved!.name}`)
    const registry = `/v2/oci/${approved!.name}`

    // docker login: the ping asks for Basic credentials, and the token is the password.
    const ping = await request.get(`${env.flock}/v2/`)
    expect(ping.status()).toBe(401)
    expect(ping.headers()['www-authenticate']).toContain('Basic')
    expect((await downloadWithBasicToken(request, token, '/v2/')).status()).toBe(200)

    // docker pull name@digest: the manifest, verified, then its config and layer.
    const manifest = await downloadWithBasicToken(request, token, `${registry}/manifests/${approved!.digest}`)
    expect(manifest.status()).toBe(200)
    expect(manifest.headers()['docker-content-digest']).toBe(approved!.digest)
    const body = (await manifest.json()) as { config: { digest: string }; layers: { digest: string }[] }
    for (const blob of [body.config.digest, ...body.layers.map((l) => l.digest)]) {
      expect((await downloadWithBasicToken(request, token, `${registry}/blobs/${blob}`)).status(), blob).toBe(200)
    }

    // A tag is served only while it points at an approved digest.
    const tagged = await downloadWithBasicToken(request, token, `${registry}/manifests/stable`)
    expect(tagged.status()).toBe(200)
    expect(tagged.headers()['docker-content-digest']).toBe(approved!.digest)

    for (const ref of [other!.digest, '2.0']) {
      const denied = await downloadWithBasicToken(request, token, `${registry}/manifests/${ref}`)
      expect(denied.status(), ref).toBe(403)
      const problem = (await denied.json()) as { errors: { code: string }[] }
      expect(problem.errors[0]!.code).toBe('DENIED')
    }
  })

  test('Trivy findings make an image red, and its fix path says what to rebuild', async ({ signIn, seed, upstream }) => {
    const [image] = await seed.images('worker')
    await upstream.trivy(image!, [
      { id: 'CVE-2099-7001', pkg: 'libssl3', installed: '3.3.1-r0', fixed: '3.3.2-r0', severity: 'HIGH', title: 'openssl: made-up TLS flaw' },
    ])
    const project = seed.project('jobs')

    const dana = await signIn(people.developer)
    await dana.requests.goto()
    await dana.requests.ask(project, 'Background jobs run on this image.', seed.dockerfile([image!]), 'Images')
    await expect(dana.request.tier(image!.name)).toHaveText('Red')
    await expect(dana.request.advisories(image!.name)).toContainText('CVE-2099-7001')
    await expect(dana.request.advisories(image!.name)).toContainText('libssl3 3.3.1-r0 (fixed in 3.3.2-r0)')
  })
})
