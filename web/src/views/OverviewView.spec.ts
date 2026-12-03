import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import OverviewView from './OverviewView.vue'
import { useAuth } from '../auth/useAuth'
import { fakeFetch, render } from '../testing/fakeFetch'

describe('overview status check', () => {
  beforeEach(() => {
    useAuth().profile.value = { id: '1', displayName: 'Dana Dev', provider: 'keycloak', roles: ['flock.developer'], permissions: ['flock.read', 'flock.request'], warnings: [] }
  })
  afterEach(() => {
    vi.unstubAllGlobals()
    useAuth().profile.value = null
  })

  it('shows a rejection with its reason and alternative', async () => {
    fakeFetch({
      [`GET /api/v1/status?purl=${encodeURIComponent('pkg:npm/moment@2.30.1')}`]: {
        purl: 'pkg:npm/moment@2.30.1',
        state: 'Rejected',
        reason: 'In maintenance mode. Use pkg:npm/dayjs@1.11.13 instead.',
        newerVersionsHeldBack: [],
        alternatives: ['pkg:npm/dayjs@1.11.13'],
        decision: { by: 'Sam Shepherd', at: new Date().toISOString(), requestId: 'r1' },
      },
    })
    const { wrapper } = await render(OverviewView)

    await wrapper.find('#purl').setValue('pkg:npm/moment@2.30.1')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(wrapper.find('[data-test=result]').text()).toContain('Rejected')
    expect(wrapper.find('[data-test=alternatives]').text()).toContain('pkg:npm/dayjs@1.11.13')
    expect(wrapper.find('[data-test=decision]').text()).toContain('Sam Shepherd')
    wrapper.unmount()
  })

  it('points to the waiting request, and to newer versions held back', async () => {
    fakeFetch({
      [`GET /api/v1/status?purl=${encodeURIComponent('pkg:npm/left-pad@1.3.0')}`]: {
        purl: 'pkg:npm/left-pad@1.3.0',
        state: 'Approved',
        newerVersionsHeldBack: [{ version: '1.4.0', state: 'Unknown' }],
        alternatives: [],
        pendingRequestId: 'abc',
      },
    })
    const { wrapper } = await render(OverviewView)

    await wrapper.find('#purl').setValue('pkg:npm/left-pad@1.3.0')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(wrapper.find('[data-test=held-back]').text()).toContain('1.4.0')
    expect(wrapper.find('[data-test=pending] a').attributes('href')).toBe('/requests/abc')
    wrapper.unmount()
  })
})
