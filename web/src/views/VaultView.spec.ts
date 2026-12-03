import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import VaultView from './VaultView.vue'
import type { ProvisioningToken } from '../api/types'
import { fakeFetch, render } from '../testing/fakeFetch'

const entra: ProvisioningToken = {
  id: 'pppppppp-0000-0000-0000-000000000001',
  name: 'Entra ID',
  prefix: 'scim_abc123',
  createdBy: 'Sam Super',
  createdAt: new Date().toISOString(),
  expiresAt: new Date(Date.now() + 365 * 86400000).toISOString(),
}

describe('keys and vaults', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('shows a new provisioning token once, with where to point the SCIM client', async () => {
    let listed: ProvisioningToken[] = []
    const calls = fakeFetch({
      'GET /api/v1/provisioning/tokens': () => listed,
      'POST /api/v1/provisioning/tokens': () => {
        listed = [entra]
        return { id: entra.id, name: entra.name, prefix: entra.prefix, expiresAt: entra.expiresAt, token: 'scim_abc123secret', scimEndpoint: '/scim/v2' }
      },
    })
    const { wrapper } = await render(VaultView)
    expect(wrapper.find('[data-test=none]').exists()).toBe(true)

    await wrapper.find('#provisioning-name').setValue('Entra ID')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ name: 'Entra ID', days: 365 })
    expect(wrapper.find('[data-test=token]').text()).toBe('scim_abc123secret')
    expect(wrapper.find('[data-test=endpoint]').text()).toBe(`${window.location.origin}/scim/v2`)
    expect(wrapper.find('[data-test=tokens]').text()).toContain('scim_abc123…')
    expect(wrapper.find('[data-test=tokens]').text()).not.toContain('secret')
    wrapper.unmount()
  })

  it('revokes a provisioning token', async () => {
    let listed: ProvisioningToken[] = [entra]
    const calls = fakeFetch({
      'GET /api/v1/provisioning/tokens': () => listed,
      [`DELETE /api/v1/provisioning/tokens/${entra.id}`]: () => {
        listed = [{ ...entra, revokedAt: new Date().toISOString() }]
        return undefined
      },
    })
    const { wrapper } = await render(VaultView)

    await wrapper.find('[aria-label="Revoke Entra ID"]').trigger('click')
    await flushPromises()

    expect(calls.some((c) => c.method === 'DELETE')).toBe(true)
    expect(wrapper.find('[data-test=tokens]').text()).toContain('Revoked')
    wrapper.unmount()
  })
})
