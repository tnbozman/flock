import { ref } from 'vue'
import type { Inbox, NotificationView } from './api/types'
import { api } from './auth/useAuth'

/** The signed-in person's inbox, shared by the bell in the header and the notifications page. */
export const inbox = ref<Inbox>({ items: [], unread: 0 })

export async function refreshInbox(): Promise<Inbox> {
  inbox.value = await api.get<Inbox>('/api/v1/notifications')
  return inbox.value
}

/** Marks these notifications read, or every one when none are named. */
export async function markRead(ids?: string[]): Promise<void> {
  await api.post<number>('/api/v1/notifications/read', ids ? { ids } : { all: true })
  await refreshInbox()
}

/** How each kind of notification looks. */
export const notificationKinds: Record<string, { icon: string; severity: 'danger' | 'warn' | 'success' | 'info' }> = {
  quarantined: { icon: 'pi pi-exclamation-triangle', severity: 'danger' },
  lost: { icon: 'pi pi-question-circle', severity: 'warn' },
  'request-approved': { icon: 'pi pi-check-circle', severity: 'success' },
  'request-rejected': { icon: 'pi pi-ban', severity: 'danger' },
  'request-waiting': { icon: 'pi pi-clock', severity: 'info' },
  'upstream-changed': { icon: 'pi pi-shield', severity: 'danger' },
  'watch-failing': { icon: 'pi pi-eye-slash', severity: 'warn' },
}

export function kindOf(n: Pick<NotificationView, 'kind'>) {
  return notificationKinds[n.kind] ?? { icon: 'pi pi-bell', severity: 'info' as const }
}

/** A link inside flock is routed; anything else opens as a page of its own. */
export function isInternal(link: string): boolean {
  return link.startsWith('/') && !link.startsWith('//')
}
