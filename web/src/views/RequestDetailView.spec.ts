import { afterEach, describe, expect, it, vi } from 'vitest'
import RequestDetailView from './RequestDetailView.vue'
import { fakeFetch, render } from '../testing/fakeFetch'
import { detail, item, redEvidence, summary } from '../testing/samples'
import { useAuth } from '../auth/useAuth'

describe('a request', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('shows the tree grouped by what it needs, blocked first, and what was skipped', async () => {
    const request = detail({ skipped: ['internal-lib: a link to a local folder'] }, [
      item('left-pad', '1.3.0', 'New'),
      item('@types/node', '22.2.0', 'InFlock', { direct: false }),
      item('event-stream', '3.3.6', 'HashMismatch', { note: 'Upstream serves sha512-b, the lockfile says sha512-a.' }),
    ])
    fakeFetch({ [`GET /api/v1/requests/${request.summary.id}`]: request })
    const { wrapper } = await render(RequestDetailView, { id: request.summary.id })

    const groups = wrapper.findAll('[data-test^=group-]').map((g) => g.attributes('data-test'))
    expect(groups).toEqual(['group-HashMismatch', 'group-New', 'group-InFlock'])
    expect(wrapper.find('[data-test=group-HashMismatch]').text()).toContain('sha512-a')
    expect(wrapper.find('[data-test=skipped]').text()).toContain('internal-lib')
    expect(wrapper.find('[data-test=status]').text()).toBe('Waiting for review')
    wrapper.unmount()
  })

  it('shows who rejected it and why', async () => {
    const request = detail({
      summary: summary({ status: 'Rejected' }),
      decidedByName: 'Sam Shepherd',
      decidedAt: new Date().toISOString(),
      decisionReason: 'Unmaintained. Use pkg:npm/string.prototype.padstart@3.1.6 instead.',
    })
    fakeFetch({ [`GET /api/v1/requests/${request.summary.id}`]: request })
    const { wrapper } = await render(RequestDetailView, { id: request.summary.id })

    expect(wrapper.find('[data-test=decision]').text()).toContain('Rejected by Sam Shepherd')
    expect(wrapper.find('[data-test=decision]').text()).toContain('string.prototype.padstart')
    wrapper.unmount()
  })

  it('shows the vet check: tier, evidence and advisories, and who it waits for', async () => {
    useAuth().profile.value = { id: '1', displayName: 'Casey', provider: 'keycloak', roles: [], permissions: ['flock.read', 'flock.assess'], warnings: [] }
    const request = detail({ summary: summary({ tier: 'Red', needsAssessmentCount: 1 }) }, [item('left-pad', '1.1.3', 'New', { evidence: redEvidence() })])
    fakeFetch({ [`GET /api/v1/requests/${request.summary.id}`]: request })
    const { wrapper } = await render(RequestDetailView, { id: request.summary.id })

    expect(wrapper.find('[data-test=tier-left-pad]').text()).toBe('Red')
    expect(wrapper.find('[data-test=signals-left-pad]').text()).toContain('same publisher')
    expect(wrapper.find('[data-test=advisories-left-pad]').text()).toContain('known exploited')
    expect(wrapper.find('[data-test=advisories-left-pad]').text()).toContain('EPSS 42%')
    expect(wrapper.find('[data-test=needs-assessment]').text()).toContain('Waiting for a cyber lead')
    expect(wrapper.find('[data-test=assess-left-pad]').attributes('href')).toBe('/advisories?purl=pkg:npm/left-pad@1.1.3')
    useAuth().profile.value = null
    wrapper.unmount()
  })

  it('lists the files flock hashed for a Maven version', async () => {
    const jar = 'a'.repeat(64)
    const request = detail({ summary: summary({ ecosystem: 'maven' }) }, [
      item('org.slf4j/slf4j-api', '2.0.9', 'New', {
        purl: 'pkg:maven/org.slf4j/slf4j-api@2.0.9',
        files: `slf4j-api-2.0.9.jar sha256:${jar} sha1:${'b'.repeat(40)}\nslf4j-api-2.0.9.pom sha256:${'c'.repeat(64)} sha1:${'d'.repeat(40)}\n`,
      }),
    ])
    fakeFetch({ [`GET /api/v1/requests/${request.summary.id}`]: request })
    const { wrapper } = await render(RequestDetailView, { id: request.summary.id })

    const files = wrapper.find('[data-test="files-org.slf4j/slf4j-api"]')
    expect(files.find('summary').text()).toContain('2 files, each hashed by flock')
    expect(files.text()).toContain('slf4j-api-2.0.9.jar')
    expect(files.find('[title]').attributes('title')).toBe(`sha256 ${jar}`)
    wrapper.unmount()
  })
})
