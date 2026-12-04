import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import GroupsView from './GroupsView.vue'
import { useAuth } from '../auth/useAuth'
import { fakeFetch, render } from '../testing/fakeFetch'
import { group } from '../testing/samples'

function signIn(permissions: string[]) {
  useAuth().profile.value = { id: '1', displayName: 'Ada Admin', provider: 'keycloak', roles: [], permissions, warnings: [] } as never
}

const retail = group('retail', { kind: 'portfolio', name: 'Retail', allProjects: ['shop-web'] })
const shop = group('APP-0042', { name: 'Shop', parent: 'retail', projects: ['shop-web'], allProjects: ['shop-web'], internetFacing: true, criticality: 'critical' })

describe('groups', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    useAuth().profile.value = null
  })

  it('shows portfolios with their applications inside, for everyone to read', async () => {
    signIn(['flock.read'])
    fakeFetch({ 'GET /api/v1/groups': [shop, retail], 'GET /api/v1/teams': [] })
    const { wrapper } = await render(GroupsView)

    expect(wrapper.findAll('[data-test=group-name]').map((n) => n.text())).toEqual(['Retail', 'Shop'])
    expect(wrapper.find('[data-key=APP-0042]').text()).toContain('Internet-facing')
    expect(wrapper.find('[data-key=APP-0042] [data-test=criticality]').text()).toBe('Critical')
    expect(wrapper.find('[data-test=new-group]').exists()).toBe(false)

    await wrapper.find('[data-key=APP-0042] button').trigger('click')
    expect(wrapper.find('[data-test=projects]').text()).toContain('shop-web')
    expect(wrapper.find('[data-test=edit-group]').exists()).toBe(false)
  })

  it('lets an admin register an application by the key their GRC platform knows it by', async () => {
    signIn(['flock.read', 'flock.administer'])
    let saved: unknown[] = [retail]
    const calls = fakeFetch({
      'GET /api/v1/groups': () => saved,
      'GET /api/v1/teams': [{ id: 't1', name: 'Payments team' }],
      'POST /api/v1/groups': (call: { body?: unknown }) => {
        const created = group('APP-0099', { name: 'Payments', canManage: true, projects: ['payments-api'] })
        saved = [retail, created]
        return { ...created, echo: call.body }
      },
    })
    const { wrapper } = await render(GroupsView)

    await wrapper.find('[data-test=new-group]').trigger('click')
    await wrapper.find('#group-key').setValue('APP-0099')
    await wrapper.find('#group-name').setValue('Payments')
    await wrapper.find('#group-projects').setValue('payments-api\npayments-api\n')
    await wrapper.find('[data-test=group-form]').trigger('submit')
    await flushPromises()

    const post = calls.find((c) => c.method === 'POST')
    expect(post?.body).toMatchObject({ key: 'APP-0099', name: 'Payments', kind: 'application', projects: ['payments-api'], criticality: 'medium' })
    expect(wrapper.find('[data-test=group-form]').exists()).toBe(false)
    expect(wrapper.find('[data-test=group-details]').text()).toContain('payments-api')
  })

  it('lets a team lead edit their application but not move it or change its owner', async () => {
    signIn(['flock.read', 'flock.review'])
    fakeFetch({ 'GET /api/v1/groups': [group('shop', { canManage: true })], 'GET /api/v1/teams': [] })
    const { wrapper } = await render(GroupsView)

    await wrapper.find('[data-key=shop] button').trigger('click')
    expect(wrapper.find('[data-test=delete-group]').exists()).toBe(false)
    await wrapper.find('[data-test=edit-group]').trigger('click')
    expect(wrapper.find('#group-key').attributes('disabled')).toBeDefined()
    expect(wrapper.find('#group-name').attributes('disabled')).toBeUndefined()
  })

  it('shows an application\'s patching status, overdue fixes first, with each release\'s VEX', async () => {
    signIn(['flock.read'])
    const payments = group('payments', { name: 'Payments', internetFacing: true, environments: ['production'] })
    fakeFetch({
      'GET /api/v1/groups': [payments],
      'GET /api/v1/teams': [],
      'GET /api/v1/applications/payments/status': applicationStatus(),
    })
    const { wrapper } = await render(GroupsView, {}, '/groups?app=payments')

    const panel = wrapper.find('[data-test=app-status]')
    expect(panel.find('[data-test=status-summary]').text()).toContain('1 overdue')
    expect(panel.find('[data-test=status-source]').text()).toContain('release SBOMs')
    expect(panel.find('[data-id="supplychain.app.fixes_in_window"]').text()).toContain('fail')
    const finding = panel.find('[data-test=finding]')
    expect(finding.attributes('data-state')).toBe('overdue')
    expect(finding.text()).toContain('npm/@types/node@22.1.0')
    expect(finding.text()).toContain('22.2.0')
    expect(panel.find('[data-test=release]').text()).toContain('1.0.0')
    expect(panel.find('[data-test=record-release]').exists()).toBe(false)
  })

  it('lists unsupported components an application ships, with what upstream said', async () => {
    signIn(['flock.read'])
    const payments = group('payments', { name: 'Payments', environments: ['production'] })
    fakeFetch({
      'GET /api/v1/groups': [payments],
      'GET /api/v1/teams': [],
      'GET /api/v1/applications/payments/status': {
        ...applicationStatus(),
        unsupported: [
          { purl: 'pkg:npm/left-pad@1.3.0', why: 'deprecated', detail: 'use String.prototype.padStart()', environments: ['production'] },
          { purl: 'pkg:pypi/requests@2.32.3', why: 'lost', detail: null, environments: ['production'] },
        ],
      },
    })
    const { wrapper } = await render(GroupsView, {}, '/groups?app=payments')

    const rows = wrapper.findAll('[data-test=unsupported-component]')
    expect(rows).toHaveLength(2)
    const [deprecated, lost] = rows
    expect(deprecated?.attributes('data-why')).toBe('deprecated')
    expect(deprecated?.text()).toContain('npm/left-pad@1.3.0')
    expect(deprecated?.text()).toContain('use String.prototype.padStart()')
    expect(lost?.text()).toContain('Gone upstream')
  })

  it('lets the owning team\'s lead record a release by hand', async () => {
    signIn(['flock.read', 'flock.review', 'flock.sbom.write'])
    const payments = group('payments', { name: 'Payments', canManage: true, environments: ['production', 'staging'] })
    const calls = fakeFetch({
      'GET /api/v1/groups': [payments],
      'GET /api/v1/teams': [],
      'GET /api/v1/applications/payments/status': applicationStatus(),
      'POST /api/v1/applications/payments/sboms?version=1.1.0&environment=staging': { environment: 'staging', version: '1.1.0' },
    })
    const { wrapper } = await render(GroupsView, {}, '/groups?app=payments')

    const file = new File(['{"bomFormat":"CycloneDX","specVersion":"1.6","components":[]}'], 'bom.json', { type: 'application/json' })
    const input = wrapper.find('[data-test=sbom-file]')
    Object.defineProperty(input.element, 'files', { value: [file] })
    await input.trigger('change')
    await wrapper.find('[data-test=release-version]').setValue('1.1.0')
    await wrapper.find('[data-test=release-environment]').setValue('staging')
    await wrapper.find('[data-test=record-release]').trigger('submit')
    await flushPromises()

    const post = calls.find((c) => c.method === 'POST')
    expect(post?.body).toMatchObject({ bomFormat: 'CycloneDX' })
    expect(calls.filter((c) => c.url === '/api/v1/applications/payments/status')).toHaveLength(2)
  })
})

function applicationStatus() {
  return {
    schema: 'flock.evidence.application/v1',
    key: 'payments',
    name: 'Payments',
    criticality: 'high',
    internetFacing: true,
    environments: ['production'],
    source: 'sbom',
    evaluatedAt: '2026-12-16T09:00:00Z',
    summary: { passed: 4, failed: 1, manual: 0, overdue: 1, inWindow: 0, noFix: 0, accepted: 0 },
    checks: [
      { id: 'supplychain.app.sbom_current', outcome: 'pass', observation: 'Every environment has its SBOM.', counts: {} },
      { id: 'supplychain.app.fixes_in_window', outcome: 'fail', observation: '1 fixes have been available longer than their window allows.', counts: { overdue: 1 } },
    ],
    releases: [{ environment: 'production', version: '1.0.0', sha256: 'abc', components: 2, unidentified: 0, recordedBy: 'github.com/acme/payments-api', recordedAt: '2026-12-01T09:00:00Z', current: true }],
    findings: [
      {
        purl: 'pkg:npm/%40types/node@22.1.0',
        advisory: 'GHSA-f1ck-mod0-0002',
        aliases: ['CVE-2099-0002'],
        summary: 'Type definitions',
        severity: 'moderate',
        knownExploited: false,
        malicious: false,
        fixedIn: '22.2.0',
        state: 'overdue',
        fixAvailableSince: '2026-12-01T09:00:00Z',
        due: '2026-12-15T09:00:00Z',
        windowHours: 336,
        acceptedUntil: null,
        environments: ['production'],
        url: 'https://osv.dev/vulnerability/GHSA-f1ck-mod0-0002',
      },
    ],
  }
}
