import { afterEach, describe, expect, it, vi } from 'vitest'
import NotificationBell from './NotificationBell.vue'
import { fakeFetch, problem, render } from '../testing/fakeFetch'
import { inbox } from '../notifications'

describe('notification bell', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    inbox.value = { items: [], unread: 0 }
  })

  it('shows how many are unread and leads to the notifications', async () => {
    fakeFetch({ 'GET /api/v1/notifications': { items: [], unread: 3 } })
    const { wrapper } = await render(NotificationBell)

    expect(wrapper.find('[data-test=unread-count]').text()).toBe('3')
    expect(wrapper.find('[data-test=notifications-bell]').attributes('href')).toBe('/notifications')
    expect(wrapper.find('[data-test=notifications-bell]').attributes('aria-label')).toBe('Notifications, 3 unread')
    wrapper.unmount()
  })

  it('shows no count when nothing is unread', async () => {
    fakeFetch({ 'GET /api/v1/notifications': { items: [], unread: 0 } })
    const { wrapper } = await render(NotificationBell)

    expect(wrapper.find('[data-test=unread-count]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('stays quiet when the inbox cannot be read', async () => {
    fakeFetch({ 'GET /api/v1/notifications': problem(503, 'Unavailable') })
    const { wrapper } = await render(NotificationBell)

    expect(wrapper.find('[data-test=notifications-bell]').exists()).toBe(true)
    expect(wrapper.find('[data-test=unread-count]').exists()).toBe(false)
    wrapper.unmount()
  })
})
