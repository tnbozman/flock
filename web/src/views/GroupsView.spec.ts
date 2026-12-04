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
})
