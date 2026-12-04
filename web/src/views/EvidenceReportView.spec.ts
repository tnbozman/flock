import { afterEach, describe, expect, it, vi } from 'vitest'
import EvidenceReportView from './EvidenceReportView.vue'
import { useAuth } from '../auth/useAuth'
import { fakeFetch, render } from '../testing/fakeFetch'
import { group, sampleReport } from '../testing/samples'

const catalogue = {
  schema: 'flock.evidence.catalogue/v1',
  themes: [],
  checks: [
    {
      id: 'supplychain.gate.hash_verified',
      scope: 'platform',
      theme: 'integrity',
      title: 'Every download matched its approved hash',
      passesWhen: '…',
      proves: '…',
      leavesOut: 'Whether the approved version itself was trustworthy.',
      coverage: 'part',
      evaluation: 'automatic',
    },
  ],
}

function signIn() {
  useAuth().profile.value = { id: '1', displayName: 'Cy Lead', provider: 'keycloak', roles: [], permissions: ['flock.evidence'], warnings: [] } as never
}

describe('the board report', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    useAuth().profile.value = null
  })

  it('reads one line per product, late ones first, and every check across the month', async () => {
    signIn()
    fakeFetch({
      'GET /api/v1/evidence/report': sampleReport(),
      'GET /api/v1/evidence/catalogue': catalogue,
      'GET /api/v1/groups': [],
    })
    const { wrapper } = await render(EvidenceReportView)

    expect(wrapper.find('[data-test=report-period]').text()).toContain('2026-11-01 to 2026-11-30')
    expect(wrapper.find('[data-test=continuity]').text()).toContain('All 30 days sealed and signed')
    expect(wrapper.find('[data-test=portfolio]').text()).toContain('1 of 2 applications')
    const products = wrapper.findAll('[data-test=report-product]')
    expect(products.map((p) => p.attributes('data-key'))).toEqual(['payments', 'cards'])
    expect(products[0]?.text()).toContain('3 days late')
    const check = wrapper.find('[data-test=report-check][data-id="supplychain.gate.hash_verified"]')
    expect(check.text()).toContain('Every download matched its approved hash')
    expect(check.text()).toContain('29')
    expect(check.text()).toContain('2026-11-14')
    expect(check.text()).toContain('Whether the approved version itself was trustworthy.')
    expect(wrapper.find('[data-test=print]').exists()).toBe(true)
    expect(wrapper.find('[data-test=download-csv]').exists()).toBe(true)
  })

  it('names the days that were never sealed or no longer chain', async () => {
    signIn()
    fakeFetch({
      'GET /api/v1/evidence/report': sampleReport({ continuity: { expected: 30, sealed: 29, missing: ['2026-11-14'], brokenLinks: ['2026-11-20'] } }),
      'GET /api/v1/evidence/catalogue': catalogue,
      'GET /api/v1/groups': [],
    })
    const { wrapper } = await render(EvidenceReportView)

    const continuity = wrapper.find('[data-test=continuity]').text()
    expect(continuity).toContain('29 of 30 days sealed')
    expect(continuity).toContain('2026-11-14')
    expect(continuity).toContain('2026-11-20')
  })

  it('says products could not be evaluated rather than showing none', async () => {
    signIn()
    fakeFetch({
      'GET /api/v1/evidence/report': sampleReport({ products: [], productsUnavailable: "The advisory feeds didn't answer." }),
      'GET /api/v1/evidence/catalogue': catalogue,
      'GET /api/v1/groups': [],
    })
    const { wrapper } = await render(EvidenceReportView)

    expect(wrapper.find('[data-test=products-unavailable]').text()).toContain("The advisory feeds didn't answer.")
    expect(wrapper.find('[data-test=report-product]').exists()).toBe(false)
  })

  it('reports for a portfolio when it is linked to one', async () => {
    signIn()
    const calls = fakeFetch({
      'GET /api/v1/evidence/report?group=retail': sampleReport({ scope: { kind: 'portfolio', key: 'retail', name: 'Retail' } }),
      'GET /api/v1/evidence/catalogue': catalogue,
      'GET /api/v1/groups': [group('retail', { name: 'Retail', kind: 'portfolio' })],
    })
    const { wrapper } = await render(EvidenceReportView, {}, '/?group=retail')

    expect(calls.some((c) => c.url === '/api/v1/evidence/report?group=retail')).toBe(true)
    expect(wrapper.find('h1').text()).toContain('Retail')
  })
})
