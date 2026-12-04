import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import Select from 'primevue/select'
import InsightsView from './InsightsView.vue'
import type { Dashboard, ReplayResult } from '../api/types'
import { useAuth } from '../auth/useAuth'
import { fakeFetch, problem, render } from '../testing/fakeFetch'
import { group } from '../testing/samples'

const dashboard = (days = 30): Dashboard => ({
  days,
  from: new Date(Date.now() - days * 86400000).toISOString(),
  to: new Date().toISOString(),
  requests: { submitted: 12, approved: 8, autoApproved: 4, rejected: 2, pending: 2, medianHoursToDecision: 3.5, autoApprovalRate: 0.5 },
  byEcosystem: [
    { ecosystem: 'npm', submitted: 9, approved: 6, rejected: 2, pending: 1, medianHoursToDecision: 2 },
    { ecosystem: 'pypi', submitted: 3, approved: 2, rejected: 0, pending: 1, medianHoursToDecision: 30 },
  ],
  tiers: { green: 10, amber: 5, red: 1 },
  topSignals: [{ code: 'new-package', versions: 4 }],
  safety: { quarantined: 3, riskAccepted: 1, lostSheep: 2, integrityMismatches: 0, watchFailures: 0, scans: 5, headCounts: 7 },
  daily: [
    { day: '2026-12-02', submitted: 4, approved: 3, rejected: 0 },
    { day: '2026-12-03', submitted: 8, approved: 5, rejected: 2 },
  ],
  highlights: ['pypi requests wait longest for a person: 30 hours at the median.'],
})

const replay: ReplayResult = {
  rule: { tiers: ['amber', 'green'], ecosystems: [], holdSignals: [], days: 90 },
  from: new Date().toISOString(),
  to: new Date().toISOString(),
  considered: 12,
  wouldAutoApprove: 9,
  agreedWithPeople: 4,
  stillPending: 1,
  wouldHaveLetIn: [
    {
      requestId: 'r-typo',
      ecosystem: 'npm',
      project: 'checkout',
      tier: 'amber',
      submittedAt: new Date().toISOString(),
      outcome: 'Rejected',
      decidedBy: 'Sam Shepherd',
      reason: 'A typosquat of lodash.',
      versions: ['lodahs@1.0.0'],
    },
  ],
  wouldSendToReview: [],
  autoApprovedToday: 4,
  reviewHoursSaved: 14,
  verdict: 'Over the last 90 days the rule would have auto-approved 9 of 12 requests, including 1 a person rejected.',
}

function signIn(permissions: string[]) {
  useAuth().profile.value = { id: '1', displayName: 'Ari Admin', provider: 'keycloak', roles: ['flock.admin'], permissions, warnings: [] } as never
}

describe('insights', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    useAuth().profile.value = null
  })

  it('shows how requests were decided, what sent them to review and what kept the flock safe', async () => {
    signIn(['flock.read'])
    fakeFetch({ 'GET /api/v1/insights/dashboard?days=30': dashboard() })
    const { wrapper } = await render(InsightsView)

    expect(wrapper.find('[data-test=highlights]').text()).toContain('pypi requests wait longest')
    expect(wrapper.find('[data-test=tile-submitted]').text()).toContain('12')
    expect(wrapper.find('[data-test=tile-approved]').text()).toContain('50% by policy')
    expect(wrapper.find('[data-test=tile-wait]').text()).toContain('3.5 h')
    expect(wrapper.find('[data-test=ecosystems]').text()).toContain('30 h')
    expect(wrapper.findAll('[data-test=daily] > div')).toHaveLength(2)
    expect(wrapper.find('[data-test=signals]').text()).toContain('new-package')
    expect(wrapper.find('[data-test=safety]').text()).toContain('Lost sheep gone')
    // Only admins try rules.
    expect(wrapper.find('[data-test=replay]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('changes the window', async () => {
    signIn(['flock.read'])
    const calls = fakeFetch({ 'GET /api/v1/insights/dashboard?days=30': dashboard(), 'GET /api/v1/insights/dashboard?days=90': dashboard(90) })
    const { wrapper } = await render(InsightsView)

    const ninety = wrapper.findAll('[data-test=window] button, [data-test=window] [role=radio], [data-test=window] div').find((b) => b.text() === '90 days')
    await ninety!.trigger('click')
    await flushPromises()

    expect(calls.map((c) => c.url)).toContain('/api/v1/insights/dashboard?days=90')
    expect(wrapper.text()).toContain('Requests in the last 90 days')
    wrapper.unmount()
  })

  it('narrows the dashboard to an application or portfolio', async () => {
    signIn(['flock.read'])
    const calls = fakeFetch({
      'GET /api/v1/insights/dashboard?days=30': dashboard(),
      'GET /api/v1/groups': [group('APP-0042', { name: 'Shop' })],
      'GET /api/v1/insights/dashboard?days=30&group=APP-0042': { ...dashboard(), group: 'APP-0042', highlights: ['Only Shop.'] },
    })
    const { wrapper } = await render(InsightsView)

    const select = wrapper.findComponent(Select)
    select.vm.$emit('update:modelValue', 'APP-0042')
    select.vm.$emit('change', { value: 'APP-0042' })
    await flushPromises()

    expect(calls.map((c) => c.url)).toContain('/api/v1/insights/dashboard?days=30&group=APP-0042')
    expect(wrapper.find('[data-test=highlights]').text()).toBe('Only Shop.')
    wrapper.unmount()
  })

  it('replays a looser rule and puts what it would have let in first', async () => {
    signIn(['flock.read', 'flock.administer'])
    const calls = fakeFetch({ 'GET /api/v1/insights/dashboard?days=30': dashboard(), 'POST /api/v1/insights/replay': replay })
    const { wrapper } = await render(InsightsView)

    await wrapper.find('[data-test=tier-amber] input').setValue(true)
    await wrapper.find('[data-test=run-replay]').trigger('click')
    await flushPromises()

    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ tiers: ['green', 'amber'], ecosystems: [], holdSignals: [], days: 90 })
    expect(wrapper.find('[data-test=verdict]').text()).toContain('including 1 a person rejected')
    expect(wrapper.find('[data-test=would-auto]').text()).toBe('9 of 12')
    expect(wrapper.find('[data-test=let-in]').text()).toContain('checkout (npm, amber): lodahs@1.0.0')
    expect(wrapper.find('[data-test=let-in]').text()).toContain('A typosquat of lodash.')
    expect(wrapper.find('[data-test=let-in] a').attributes('href')).toBe('/requests/r-typo')
    wrapper.unmount()
  })

  it('says why a rule was refused', async () => {
    signIn(['flock.read', 'flock.administer'])
    fakeFetch({
      'GET /api/v1/insights/dashboard?days=30': dashboard(),
      'POST /api/v1/insights/replay': problem(400, 'Rule not replayed', 'Say which tiers the rule auto-approves.'),
    })
    const { wrapper } = await render(InsightsView)

    await wrapper.find('[data-test=run-replay]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test=replay-problem]').text()).toContain('Say which tiers')
    wrapper.unmount()
  })
})
