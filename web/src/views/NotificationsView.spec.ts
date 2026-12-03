import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import NotificationsView from './NotificationsView.vue'
import { fakeFetch, problem, render } from '../testing/fakeFetch'
import { inbox } from '../notifications'
import type { Inbox, NotificationView } from '../api/types'

function note(overrides: Partial<NotificationView> = {}): NotificationView {
  return {
    id: 'n1',
    kind: 'quarantined',
    title: 'left-pad@1.1.3 is quarantined',
    body: 'GHSA-f1ck-kev0-0001, known exploited. A cyber lead can assess it in flock.',
    link: '/advisories?purl=pkg%3Anpm%2Fleft-pad%401.1.3',
    subject: 'pkg:npm/left-pad@1.1.3',
    createdAt: new Date().toISOString(),
    read: false,
    forRole: false,
    ...overrides,
  }
}

describe('notifications', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    inbox.value = { items: [], unread: 0 }
  })

  it('lists what happened, newest first, with the unread ones marked', async () => {
    fakeFetch({
      'GET /api/v1/notifications': {
        items: [note(), note({ id: 'n2', kind: 'request-approved', title: 'payments-web was approved', read: true, link: '/requests/r1' })],
        unread: 1,
      },
    })
    const { wrapper } = await render(NotificationsView)

    const items = wrapper.findAll('[data-test=notification]')
    expect(items.map((i) => i.find('[data-test=notification-title]').text())).toEqual(['left-pad@1.1.3 is quarantined', 'payments-web was approved'])
    expect(items.map((i) => i.attributes('data-read'))).toEqual(['false', 'true'])
    expect(wrapper.find('[data-test=mark-all-read]').exists()).toBe(true)
    wrapper.unmount()
  })

  it('says when all is quiet', async () => {
    fakeFetch({ 'GET /api/v1/notifications': { items: [], unread: 0 } })
    const { wrapper } = await render(NotificationsView)

    expect(wrapper.find('[data-test=none]').text()).toContain('All quiet')
    expect(wrapper.find('[data-test=mark-all-read]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('opening one marks it read and follows its link', async () => {
    let read = false
    const calls = fakeFetch({
      'GET /api/v1/notifications': (): Inbox => ({ items: [note({ read })], unread: read ? 0 : 1 }),
      'POST /api/v1/notifications/read': () => {
        read = true
        return 1
      },
    })
    const { wrapper, router } = await render(NotificationsView)

    await wrapper.find('[data-test=open]').trigger('click')
    await flushPromises()

    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ ids: ['n1'] })
    expect(router.currentRoute.value.fullPath).toBe('/advisories?purl=pkg%3Anpm%2Fleft-pad%401.1.3')
    expect(inbox.value.unread).toBe(0)
    wrapper.unmount()
  })

  it('marks every one read at once', async () => {
    const calls = fakeFetch({
      'GET /api/v1/notifications': { items: [note(), note({ id: 'n2' })], unread: 2 },
      'POST /api/v1/notifications/read': 2,
    })
    const { wrapper } = await render(NotificationsView)

    await wrapper.find('[data-test=mark-all-read]').trigger('click')
    await flushPromises()

    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ all: true })
    wrapper.unmount()
  })

  it('says what went wrong', async () => {
    fakeFetch({ 'GET /api/v1/notifications': problem(503, 'Unavailable') })
    const { wrapper } = await render(NotificationsView)

    expect(wrapper.find('[data-test=problem]').text()).toContain('Unavailable')
    wrapper.unmount()
  })
})
