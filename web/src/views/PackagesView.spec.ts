import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import PackagesView from './PackagesView.vue'
import { fakeFetch, render } from '../testing/fakeFetch'

const now = new Date().toISOString()

describe('packages', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('lists the fold, and opens a package history', async () => {
    fakeFetch({
      'GET /api/v1/packages': [
        { ecosystem: 'npm', name: 'left-pad', version: '1.3.0', state: 'Approved', decidedBy: 'Sam', updatedAt: now, requestId: 'r1' },
        { ecosystem: 'npm', name: 'moment', version: '2.30.1', state: 'Rejected', reason: 'Maintenance mode.', alternative: 'pkg:npm/dayjs@1.11.13', decidedBy: 'Sam', updatedAt: now },
      ],
      'GET /api/v1/packages/history?ecosystem=npm&name=left-pad': [
        { version: '1.3.0', from: 'Unknown', to: 'Approved', reason: 'Request for payments-web', by: 'Sam', at: now, requestId: 'r1' },
      ],
    })
    const { wrapper } = await render(PackagesView)

    expect(wrapper.find('[data-test=versions]').text()).toContain('Use pkg:npm/dayjs@1.11.13 instead.')
    await wrapper.find('[data-test=versions] button').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test=history]').text()).toContain('Request for payments-web')
    wrapper.unmount()
  })

  it('opens on the search a link asked for, such as a lost sheep notification', async () => {
    const calls = fakeFetch({ 'GET /api/v1/packages?q=requests&state=MissingUpstream': [] })
    const { wrapper } = await render(PackagesView, {}, '/?q=requests&state=MissingUpstream')

    expect(calls.map((c) => c.url)).toEqual(['/api/v1/packages?q=requests&state=MissingUpstream'])
    expect((wrapper.find('#package-search').element as HTMLInputElement).value).toBe('requests')
    wrapper.unmount()
  })

  it('searches by name', async () => {
    const calls = fakeFetch({ 'GET /api/v1/packages': [], 'GET /api/v1/packages?q=left': [] })
    const { wrapper } = await render(PackagesView)

    await wrapper.find('#package-search').setValue('left')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(calls.map((c) => c.url)).toContain('/api/v1/packages?q=left')
    expect(wrapper.find('[data-test=none]').exists()).toBe(true)
    wrapper.unmount()
  })
})
