import { afterEach, describe, expect, it, vi } from 'vitest'
import RequestDetailView from './RequestDetailView.vue'
import { fakeFetch, render } from '../testing/fakeFetch'
import { detail, item, summary } from '../testing/samples'

describe('a request', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('shows the tree grouped by what it needs, blocked first, and what was skipped', async () => {
    const request = detail({ skipped: ['internal-lib: a link to a local folder'] }, [
      item('left-pad', '1.3.0', 'New'),
      item('@types/node', '22.2.0', 'InFlock', { direct: false }),
      item('event-stream', '3.3.6', 'HashMismatch', { note: 'Upstream serves sha512-b, the lockfile says sha512-a.' }),
    ])
    fakeFetch({ [`GET /api/v1/requests/${request.summary.id}`]: request })
    const { wrapper } = await render(RequestDetailView, { id: request.summary.id })

    const groups = wrapper.findAll('[data-test^=group-]').map((g) => g.attributes('data-test'))
    expect(groups).toEqual(['group-HashMismatch', 'group-New', 'group-InFlock'])
    expect(wrapper.find('[data-test=group-HashMismatch]').text()).toContain('sha512-a')
    expect(wrapper.find('[data-test=skipped]').text()).toContain('internal-lib')
    expect(wrapper.find('[data-test=status]').text()).toBe('Waiting for review')
    wrapper.unmount()
  })

  it('shows who rejected it and why', async () => {
    const request = detail({
      summary: summary({ status: 'Rejected' }),
      decidedByName: 'Sam Shepherd',
      decidedAt: new Date().toISOString(),
      decisionReason: 'Unmaintained. Use pkg:npm/string.prototype.padstart@3.1.6 instead.',
    })
    fakeFetch({ [`GET /api/v1/requests/${request.summary.id}`]: request })
    const { wrapper } = await render(RequestDetailView, { id: request.summary.id })

    expect(wrapper.find('[data-test=decision]').text()).toContain('Rejected by Sam Shepherd')
    expect(wrapper.find('[data-test=decision]').text()).toContain('string.prototype.padstart')
    wrapper.unmount()
  })
})
