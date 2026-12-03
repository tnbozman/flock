import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import AdvisoriesView from './AdvisoriesView.vue'
import { fakeFetch, render } from '../testing/fakeFetch'
import { useAuth } from '../auth/useAuth'
import type { Advisory, Assessment, Permission, VersionAdvisories } from '../api/types'

const purl = 'pkg:npm/left-pad@1.1.3'

function signIn(...permissions: Permission[]) {
  useAuth().profile.value = { id: '1', displayName: 'Casey Cyber', provider: 'keycloak', roles: [], permissions, warnings: [] }
}

function advisory(overrides: Partial<Advisory> = {}): Advisory {
  return {
    id: 'GHSA-f1ck-kev0-0001',
    aliases: ['CVE-2099-0001'],
    summary: 'left-pad pads forever on negative widths.',
    severity: 'High',
    malicious: false,
    knownExploited: true,
    epss: 0.42,
    fixedIn: ['1.2.0'],
    url: 'https://osv.dev/vulnerability/GHSA-f1ck-kev0-0001',
    severe: true,
    ...overrides,
  }
}

const quarantined = {
  ecosystem: 'npm',
  name: 'left-pad',
  version: '1.1.3',
  state: 'Quarantined',
  reason: 'GHSA-f1ck-kev0-0001, known exploited, high: left-pad pads forever. A cyber lead can assess it in flock.',
  updatedAt: new Date().toISOString(),
}

const recorded: Assessment = {
  id: 'a1',
  purl,
  advisoryIds: ['GHSA-f1ck-kev0-0001'],
  rationale: 'We never pass negative widths; not reachable.',
  assessedBy: 'Casey Cyber',
  at: new Date().toISOString(),
  expiresAt: '2027-01-02T00:00:00Z',
  live: true,
}

function answers(found: VersionAdvisories, assessments: Assessment[] = []) {
  return {
    'GET /api/v1/packages?state=Quarantined': [quarantined],
    'GET /api/v1/assessments': assessments,
    [`GET /api/v1/advisories?purl=${encodeURIComponent(purl)}`]: found,
    'POST /api/v1/assessments': recorded,
    'POST /api/v1/advisories/scan': { checked: 12, affected: [{ purl, advisoryIds: ['GHSA-f1ck-kev0-0001'], severe: true, quarantined: true }], quarantined: 1 },
  }
}

describe('advisories', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    useAuth().profile.value = null
  })

  it('shows the sick pen with why each version is there', async () => {
    signIn('flock.read')
    fakeFetch(answers({ name: 'left-pad', version: '1.1.3', advisories: [] }))
    const { wrapper } = await render(AdvisoriesView)

    expect(wrapper.find('[data-test=pen]').text()).toContain('left-pad@1.1.3')
    expect(wrapper.find('[data-test=pen]').text()).toContain('known exploited')
    expect(wrapper.find('[data-test=scan]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('checks the version named in the link, and lets a cyber lead accept the risk', async () => {
    signIn('flock.read', 'flock.assess')
    const calls = fakeFetch(answers({ name: 'left-pad', version: '1.1.3', advisories: [advisory()] }))
    const { wrapper } = await render(AdvisoriesView, {}, `/?purl=${encodeURIComponent(purl)}`)

    const shown = wrapper.find('[data-test="advisory-GHSA-f1ck-kev0-0001"]').text()
    expect(shown).toContain('Known exploited')
    expect(shown).toContain('EPSS 42%')

    await wrapper.find('[data-test=rationale]').setValue('We never pass negative widths; not reachable.')
    await wrapper.find('[data-test=assess-form]').trigger('submit')
    await flushPromises()

    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({
      purl,
      advisoryIds: ['GHSA-f1ck-kev0-0001'],
      rationale: 'We never pass negative widths; not reachable.',
      days: 30,
    })
    expect(wrapper.find('[data-test=recorded]').text()).toContain('2027-01-02')
    wrapper.unmount()
  })

  it('asks for a reason before recording anything', async () => {
    signIn('flock.read', 'flock.assess')
    const calls = fakeFetch(answers({ name: 'left-pad', version: '1.1.3', advisories: [advisory()] }))
    const { wrapper } = await render(AdvisoriesView, {}, `/?purl=${encodeURIComponent(purl)}`)

    await wrapper.find('[data-test=assess-form]').trigger('submit')
    await flushPromises()

    expect(wrapper.find('[data-test=assess-problem]').text()).toContain('Say why')
    expect(calls.some((c) => c.method === 'POST')).toBe(false)
    wrapper.unmount()
  })

  it("never offers to accept malware", async () => {
    signIn('flock.read', 'flock.assess')
    fakeFetch(answers({ name: 'left-pad', version: '1.1.3', advisories: [advisory({ id: 'MAL-2099-0003', malicious: true })] }))
    const { wrapper } = await render(AdvisoriesView, {}, `/?purl=${encodeURIComponent(purl)}`)

    expect(wrapper.find('[data-test=malware]').exists()).toBe(true)
    expect(wrapper.find('[data-test=assess-form]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('hides the assessment form from people who cannot assess', async () => {
    signIn('flock.read', 'flock.review')
    fakeFetch(answers({ name: 'left-pad', version: '1.1.3', advisories: [advisory()] }))
    const { wrapper } = await render(AdvisoriesView, {}, `/?purl=${encodeURIComponent(purl)}`)

    expect(wrapper.find('[data-test=checked]').exists()).toBe(true)
    expect(wrapper.find('[data-test=assess-form]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('scans the flock and says what it quarantined', async () => {
    signIn('flock.read', 'flock.assess')
    fakeFetch(answers({ name: 'left-pad', version: '1.1.3', advisories: [] }, [recorded]))
    const { wrapper } = await render(AdvisoriesView)

    await wrapper.find('[data-test=scan]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test=scan-result]').text()).toContain('Checked 12 versions')
    expect(wrapper.find('[data-test=scan-result]').text()).toContain('1 quarantined')
    expect(wrapper.find('[data-test=assessments]').text()).toContain('not reachable')
    wrapper.unmount()
  })
})
