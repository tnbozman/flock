import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import TeamTokens from './TeamTokens.vue'
import type { AccessToken } from '../api/types'
import { fakeFetch, render } from '../testing/fakeFetch'

const ci: AccessToken = {
  id: 'tttttttt-0000-0000-0000-000000000009',
  name: 'CI',
  prefix: 'flock_team01',
  createdAt: new Date().toISOString(),
  expiresAt: new Date(Date.now() + 90 * 86400000).toISOString(),
}

describe('team tokens', () => {
  afterEach(() => vi.unstubAllGlobals())

  it("creates a token for the team's CI and shows it once", async () => {
    let listed: AccessToken[] = []
    const calls = fakeFetch({
      'GET /api/v1/teams/team-1/tokens': () => listed,
      'POST /api/v1/teams/team-1/tokens': () => {
        listed = [ci]
        return { id: ci.id, name: ci.name, prefix: ci.prefix, expiresAt: ci.expiresAt, token: 'flock_team01secret' }
      },
    })
    const { wrapper } = await render(TeamTokens, { teams: [{ id: 'team-1', name: 'Payments' }] })
    expect(wrapper.text()).toContain('Team tokens for Payments')

    await wrapper.find('#team-token-name').setValue('CI')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ name: 'CI', days: 90 })
    expect(wrapper.find('[data-test=team-token]').text()).toBe('flock_team01secret')
    expect(wrapper.find('[data-test=team-token-list]').text()).not.toContain('secret')

    wrapper.unmount()
  })

  it('revokes a team token', async () => {
    let listed: AccessToken[] = [ci]
    const calls = fakeFetch({
      'GET /api/v1/teams/team-1/tokens': () => listed,
      [`DELETE /api/v1/teams/team-1/tokens/${ci.id}`]: () => {
        listed = [{ ...ci, revokedAt: new Date().toISOString() }]
        return undefined
      },
    })
    const { wrapper } = await render(TeamTokens, { teams: [{ id: 'team-1', name: 'Payments' }] })

    await wrapper.find('[aria-label="Revoke team token CI"]').trigger('click')
    await flushPromises()

    expect(calls.some((c) => c.method === 'DELETE')).toBe(true)
    expect(wrapper.find('[data-test=team-token-list]').text()).toContain('Revoked')
    wrapper.unmount()
  })
})
