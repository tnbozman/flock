import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import EvidenceView from './EvidenceView.vue'
import type { EvidenceDay, EvidenceStatus, RiskProfile } from '../api/types'
import { useAuth } from '../auth/useAuth'
import { fakeFetch, render } from '../testing/fakeFetch'

const today = new Date().toISOString().slice(0, 10)

function signIn(permissions: string[]) {
  useAuth().profile.value = { id: '1', displayName: 'Cy Lead', provider: 'keycloak', roles: [], permissions, warnings: [] } as never
}

const status = (overrides: Partial<EvidenceStatus> = {}): EvidenceStatus => ({
  schema: 'flock.evidence.checks/v1',
  predicateType: 'https://example/governance-day-v1',
  instance: 'flock',
  retentionDays: 730,
  signingConfigured: true,
  signingEphemeral: false,
  keyId: 'abc',
  latest: null,
  ...overrides,
})

const live = { sha256: 'a'.repeat(64), document: { review: { autoApproveGreen: false } } }
const unapproved: RiskProfile = { live, approved: null, matches: false }
const approved: RiskProfile = { live, approved: { sha256: live.sha256, approvedBy: 'Cy Lead', approvedAt: new Date().toISOString(), document: live.document }, matches: true }

const day = (overrides: Partial<EvidenceDay> = {}): EvidenceDay => ({
  schema: 'flock.evidence.checks/v1',
  instance: 'flock',
  date: today,
  scope: { kind: 'enterprise', key: null },
  policy: { sha256: live.sha256 },
  riskProfile: { sha256: null },
  summary: { passed: 1, failed: 1, manual: 1 },
  checks: [
    { id: 'supplychain.gate.hash_verified', outcome: 'fail', observation: '1 download did not match its approved hash.', counts: {} },
    { id: 'supplychain.review.separation_of_duties', outcome: 'pass', observation: 'Nobody approved their own request.', counts: {} },
    { id: 'supplychain.egress.bypass_blocked', outcome: 'manual', observation: 'Attested in the network control.', counts: {} },
  ],
  counts: {},
  sealed: false,
  final: false,
  ...overrides,
})

describe('evidence', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    useAuth().profile.value = null
  })

  it("shows today's checks so far and lets a cyber lead approve the risk profile", async () => {
    signIn(['flock.evidence', 'flock.assess'])
    let profile = unapproved
    const calls = fakeFetch({
      'GET /api/v1/evidence': status(),
      'GET /api/v1/evidence/risk-profile': () => profile,
      'POST /api/v1/evidence/risk-profile': () => (profile = approved),
      'GET /api/v1/evidence/days': [],
      'GET /api/v1/groups': [],
      [`GET /api/v1/evidence/days/${today}/checks`]: day(),
    })
    const { wrapper } = await render(EvidenceView)

    expect(wrapper.find('[data-test=profile-state]').text()).toBe('No risk profile approved yet')
    expect(wrapper.find('[data-id="supplychain.gate.hash_verified"]').attributes('data-outcome')).toBe('fail')
    expect(wrapper.find('[data-test=day-summary]').text()).toContain('Still going')
    expect(wrapper.find('[data-test=download]').exists()).toBe(false)

    await wrapper.find('[data-test=approve-profile]').trigger('click')
    await flushPromises()
    expect(calls.some((c) => c.method === 'POST')).toBe(true)
    expect(wrapper.find('[data-test=profile-state]').text()).toContain('matches the approved risk profile')
    expect(wrapper.find('[data-test=approve-profile]').exists()).toBe(false)
  })

  it('opens a sealed day from the link and offers its signed file; a collector cannot approve', async () => {
    signIn(['flock.evidence'])
    const sealed = day({ date: '2026-12-01', sealed: true, sha256: 'b'.repeat(64), previous: { date: '2026-11-30', sha256: 'c'.repeat(64) } })
    fakeFetch({
      'GET /api/v1/evidence': status(),
      'GET /api/v1/evidence/risk-profile': unapproved,
      'GET /api/v1/evidence/days': [{ date: '2026-12-01', sha256: 'b'.repeat(64), previousSha256: null, passed: 1, failed: 1, changed: true, keyId: 'abc', sealedAt: '2026-12-02T00:05:00Z' }],
      'GET /api/v1/groups': [],
      'GET /api/v1/evidence/days/2026-12-01/checks': sealed,
    })
    const { wrapper } = await render(EvidenceView, {}, '/?date=2026-12-01')

    expect(wrapper.find('[data-test=day-summary]').text()).toContain('Sealed and signed')
    expect(wrapper.find('[data-test=day-summary]').text()).toContain('after 2026-11-30')
    expect(wrapper.find('[data-test=download]').exists()).toBe(true)
    expect(wrapper.find('[data-test=approve-profile]').exists()).toBe(false)
  })

  it('says plainly when no day can be sealed for want of a key', async () => {
    signIn(['flock.evidence'])
    fakeFetch({
      'GET /api/v1/evidence': status({ signingConfigured: false }),
      'GET /api/v1/evidence/risk-profile': approved,
      'GET /api/v1/evidence/days': [],
      'GET /api/v1/groups': [],
      [`GET /api/v1/evidence/days/${today}/checks`]: day(),
    })
    const { wrapper } = await render(EvidenceView)

    expect(wrapper.find('[data-test=no-key]').text()).toContain('Assurance:Signing:KeyFile')
  })
})
