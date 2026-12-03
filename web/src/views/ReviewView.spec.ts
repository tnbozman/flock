import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import ReviewView from './ReviewView.vue'
import { fakeFetch, render } from '../testing/fakeFetch'
import { detail, summary } from '../testing/samples'

const first = summary({ id: 'aaaaaaaa-0000-0000-0000-000000000001', project: 'payments-web' })
const second = summary({ id: 'aaaaaaaa-0000-0000-0000-000000000002', project: 'billing-api', requestedByName: 'Sam' })

function answers(own: string[] = []) {
  return {
    'GET /api/v1/review/queue': [first, second],
    'GET /api/v1/requests?status=Pending&mine=true': [first, second].filter((r) => own.includes(r.id)),
    [`GET /api/v1/requests/${first.id}`]: detail({ summary: first }),
    [`GET /api/v1/requests/${second.id}`]: detail({ summary: second }),
    [`POST /api/v1/review/${first.id}/approve`]: detail({ summary: { ...first, status: 'Approved' } }),
  }
}

describe('review', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('opens the oldest request with its tree and justification', async () => {
    fakeFetch(answers())
    const { wrapper } = await render(ReviewView)

    expect(wrapper.findAll('[data-test=queue] li').map((li) => li.text())).toEqual([
      expect.stringContaining('payments-web'),
      expect.stringContaining('billing-api'),
    ])
    expect(wrapper.text()).toContain('Pads the receipts.')
    expect(wrapper.find('[data-test=group-New]').text()).toContain('left-pad@1.3.0')
    wrapper.unmount()
  })

  it('approves with a, and moves on to the next request', async () => {
    const calls = fakeFetch(answers())
    const { wrapper } = await render(ReviewView)

    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'a' }))
    await flushPromises()

    expect(calls.some((c) => c.method === 'POST' && c.url === `/api/v1/review/${first.id}/approve`)).toBe(true)
    expect(wrapper.find('[data-test=decided]').text()).toContain('payments-web: approved')
    expect(wrapper.findAll('[data-test=queue] li')).toHaveLength(1)
    expect(wrapper.find('h2').text()).toBe('billing-api')
    wrapper.unmount()
  })

  it('moves through the queue with j and k', async () => {
    fakeFetch(answers())
    const { wrapper } = await render(ReviewView)

    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'j' }))
    await flushPromises()
    expect(wrapper.find('h2').text()).toBe('billing-api')

    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'k' }))
    await flushPromises()
    expect(wrapper.find('h2').text()).toBe('payments-web')
    wrapper.unmount()
  })

  it("won't approve the reviewer's own request", async () => {
    const calls = fakeFetch(answers([first.id]))
    const { wrapper } = await render(ReviewView)

    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'a' }))
    await flushPromises()

    expect(calls.some((c) => c.method === 'POST')).toBe(false)
    expect(wrapper.text()).toContain('another reviewer has to decide')
    wrapper.unmount()
  })

  it('says so when nothing is waiting', async () => {
    fakeFetch({ 'GET /api/v1/review/queue': [], 'GET /api/v1/requests?status=Pending&mine=true': [] })
    const { wrapper } = await render(ReviewView)

    expect(wrapper.find('[data-test=empty]').text()).toContain('Nothing waiting')
    wrapper.unmount()
  })
})
