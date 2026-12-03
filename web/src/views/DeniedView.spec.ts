import { afterEach, describe, expect, it } from 'vitest'
import DeniedView from './DeniedView.vue'
import { useAuth } from '../auth/useAuth'
import { render } from '../testing/fakeFetch'

describe('access denied', () => {
  afterEach(() => (useAuth().profile.value = null))

  it('says which page was refused, what it needs, and who has it', async () => {
    useAuth().profile.value = {
      id: '1',
      displayName: 'Dana Developer',
      provider: 'keycloak',
      roles: ['flock.developer'],
      permissions: ['flock.read', 'flock.request'],
      warnings: [],
    }
    const { wrapper } = await render(DeniedView, {}, '/?from=/review&needs=flock.review')

    const text = wrapper.find('[data-test=denied]').text()
    expect(text).toContain('/review')
    expect(text).toContain('flock.team-lead')
    expect(wrapper.find('[data-test=your-roles]').text()).toContain('flock.developer')
    wrapper.unmount()
  })

  it('copes with a link that names nothing', async () => {
    useAuth().profile.value = { id: '1', displayName: 'Nia', provider: 'keycloak', roles: [], permissions: [], warnings: [] }
    const { wrapper } = await render(DeniedView, {}, '/')

    expect(wrapper.find('[data-test=denied]').exists()).toBe(true)
    expect(wrapper.find('[data-test=your-roles]').text()).toContain('none')
    wrapper.unmount()
  })
})
