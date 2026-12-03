import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import SettingsView from './SettingsView.vue'
import type { ProvisioningStatus, ReviewPolicy, TeamSummary } from '../api/types'
import { fakeFetch, problem, render } from '../testing/fakeFetch'

const policy: ReviewPolicy = { autoApproveGreen: true, allowSelfApproval: false }
const provisioning: ProvisioningStatus = {
  scimPath: '/scim/v2',
  provider: 'entra',
  configured: true,
  people: 12,
  teams: 2,
  liveTokens: 1,
  lastProvisionedAt: new Date().toISOString(),
}
const payments: TeamSummary = { id: 'team-1', name: 'Payments', members: 2, createdAt: new Date().toISOString() }

function answers(extra: Record<string, unknown> = {}) {
  return {
    'GET /api/v1/settings/review': policy,
    'GET /api/v1/provisioning': provisioning,
    'GET /api/v1/teams': [payments],
    ...extra,
  }
}

describe('settings', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('turns green auto-approval off and says who changed it', async () => {
    const calls = fakeFetch(
      answers({ 'PUT /api/v1/settings/review': () => ({ ...policy, autoApproveGreen: false, updatedBy: 'Ari Admin', updatedAt: new Date().toISOString() }) }),
    )
    const { wrapper } = await render(SettingsView)
    expect(wrapper.find('[data-test=policy-changed]').text()).toContain("Set by flock's configuration")

    await wrapper.find('#auto-approve-green').setValue(false)
    await flushPromises()

    expect(calls.find((c) => c.method === 'PUT')?.body).toEqual({ autoApproveGreen: false })
    expect(wrapper.find('[data-test=policy-changed]').text()).toContain('Last changed by Ari Admin')
    expect(wrapper.find('[data-test=policy-changed]').text()).toContain('Saved')
    wrapper.unmount()
  })

  it('shows what provisioning has brought in, and a team’s people', async () => {
    fakeFetch(
      answers({
        'GET /api/v1/teams/team-1': {
          id: 'team-1',
          name: 'Payments',
          members: [{ id: 'p1', name: 'Dana Dev', email: 'dana@example.com', active: true }],
          canManageTokens: true,
        },
      }),
    )
    const { wrapper } = await render(SettingsView)

    expect(wrapper.find('[data-test=provisioning]').text()).toContain('Provisioning from entra')
    expect(wrapper.find('[data-test=provisioning]').text()).toContain('12 people and 2 teams')
    await wrapper.find('[data-test=team-row] button').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test=members]').text()).toContain('Dana Dev')
    wrapper.unmount()
  })

  it('says when a change is refused', async () => {
    fakeFetch(answers({ 'PUT /api/v1/settings/review': problem(403, 'Not allowed') }))
    const { wrapper } = await render(SettingsView)

    await wrapper.find('#auto-approve-green').setValue(false)
    await flushPromises()

    expect(wrapper.find('[data-test=problem]').text()).toContain('Not allowed')
    wrapper.unmount()
  })
})
