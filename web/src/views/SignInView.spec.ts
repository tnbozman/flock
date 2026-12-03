import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import PrimeVue from 'primevue/config'
import { createMemoryHistory, createRouter } from 'vue-router'
import SignInView from './SignInView.vue'
import { forgetProviders } from '../auth/useAuth'

async function render(providers: unknown, ok = true) {
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(JSON.stringify(providers), { status: ok ? 200 : 503 })))
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/signin', component: SignInView }] })
  await router.push('/signin')
  const wrapper = mount(SignInView, { global: { plugins: [router, [PrimeVue, { unstyled: true }]] } })
  await flushPromises()
  return wrapper
}

describe('sign-in page', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    forgetProviders()
  })

  it('offers one button per identity provider', async () => {
    const wrapper = await render([
      { name: 'entra', displayName: 'Microsoft Entra ID', kind: 'entra', authority: 'a', clientId: 'c', scopes: [] },
      { name: 'keycloak', displayName: 'Keycloak', kind: 'keycloak', authority: 'b', clientId: 'd', scopes: [] },
    ])

    const buttons = wrapper.findAll('button')
    expect(buttons.map((b) => b.text())).toEqual(['Sign in with Microsoft Entra ID', 'Sign in with Keycloak'])
  })

  it('explains when no provider is set up', async () => {
    const wrapper = await render([])

    expect(wrapper.text()).toContain('No identity providers are set up yet')
  })
})
