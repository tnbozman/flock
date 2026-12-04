import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import TokensView from './TokensView.vue'
import type { AccessToken } from '../api/types'
import { useAuth } from '../auth/useAuth'
import { fakeFetch, render } from '../testing/fakeFetch'

const laptop: AccessToken = {
  id: 'tttttttt-0000-0000-0000-000000000001',
  name: 'work laptop',
  prefix: 'flock_abc123',
  createdAt: new Date().toISOString(),
  expiresAt: new Date(Date.now() + 30 * 86400000).toISOString(),
}

describe('access tokens', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('shows a new token once, with the npm setup', async () => {
    let listed: AccessToken[] = []
    const calls = fakeFetch({
      'GET /api/v1/tokens': () => listed,
      'POST /api/v1/tokens': () => {
        listed = [laptop]
        return { id: laptop.id, name: laptop.name, prefix: laptop.prefix, expiresAt: laptop.expiresAt, token: 'flock_abc123secret' }
      },
    })
    const { wrapper } = await render(TokensView)
    expect(wrapper.find('[data-test=none]').exists()).toBe(true)

    await wrapper.find('#token-name').setValue('work laptop')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ name: 'work laptop', days: 30 })
    expect(wrapper.find('[data-test=token]').text()).toBe('flock_abc123secret')
    expect(wrapper.find('[data-test=created]').text()).toContain(':_authToken "flock_abc123secret"')
    expect(wrapper.find('[data-test=tokens]').text()).toContain('flock_abc123…')
    expect(wrapper.find('[data-test=tokens]').text()).not.toContain('secret')
    wrapper.unmount()
  })

  it('revokes a token', async () => {
    let listed: AccessToken[] = [laptop]
    const calls = fakeFetch({
      'GET /api/v1/tokens': () => listed,
      [`DELETE /api/v1/tokens/${laptop.id}`]: () => {
        listed = [{ ...laptop, revokedAt: new Date().toISOString() }]
        return undefined
      },
    })
    const { wrapper } = await render(TokensView)

    await wrapper.find('[aria-label="Revoke work laptop"]').trigger('click')
    await flushPromises()

    expect(calls.some((c) => c.method === 'DELETE')).toBe(true)
    expect(wrapper.find('[data-test=tokens]').text()).toContain('Revoked')
    wrapper.unmount()
  })

  it('makes an agent token with only the scopes its maker holds, and shows the MCP setup', async () => {
    useAuth().profile.value = { id: 'u1', displayName: 'Dev', provider: 'keycloak', roles: ['flock.developer'], permissions: ['flock.read', 'flock.request'], warnings: [] }
    let listed: AccessToken[] = []
    const calls = fakeFetch({
      'GET /api/v1/tokens': () => listed,
      'POST /api/v1/tokens': () => {
        listed = [{ ...laptop, name: 'assistant', agent: true, scopes: ['read', 'request'] }]
        return { id: laptop.id, name: 'assistant', prefix: laptop.prefix, expiresAt: laptop.expiresAt, token: 'flock_agentsecret', scopes: ['read', 'request'] }
      },
    })
    const { wrapper } = await render(TokensView)

    await wrapper.find('#token-name').setValue('assistant')
    await wrapper.find('#token-agent').setValue(true)
    expect(wrapper.find('#scope-note').exists()).toBe(false)
    await wrapper.find('#scope-request').setValue(true)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ name: 'assistant', days: 30, agent: true, scopes: ['request'] })
    expect(wrapper.find('[data-test=agent-setup]').exists()).toBe(true)
    expect(wrapper.find('[data-test=created]').text()).toContain('/mcp')
    expect(wrapper.find('[data-test=agent-token]').exists()).toBe(true)
    useAuth().profile.value = null
    wrapper.unmount()
  })
})
