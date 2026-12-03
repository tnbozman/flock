import type { FlockRole } from './api/types'

export interface NavItem {
  label: string
  /** The flock's name for it, shown as a hint. */
  story: string
  to: string
  icon: string
  /** Shown when the person has any of these roles. */
  roles: FlockRole[]
  /** The sprint that brings it to life; undefined once it's live. */
  arrives?: number
}

const anyone: FlockRole[] = ['flock.reader', 'flock.requester', 'flock.reviewer', 'flock.assessor', 'flock.admin']

export const navigation: NavItem[] = [
  { label: 'Overview', story: 'The flock at a glance', to: '/', icon: 'pi pi-home', roles: anyone },
  { label: 'Packages', story: 'The fold', to: '/packages', icon: 'pi pi-box', roles: anyone },
  { label: 'Requests', story: 'New arrivals', to: '/requests', icon: 'pi pi-inbox', roles: ['flock.requester', 'flock.reviewer'] },
  { label: 'Review', story: 'Who joins the flock', to: '/review', icon: 'pi pi-check-square', roles: ['flock.reviewer'] },
  { label: 'Advisories', story: 'The sick pen', to: '/advisories', icon: 'pi pi-shield', roles: anyone, arrives: 4 },
  { label: 'Insights', story: 'The health of the herd', to: '/insights', icon: 'pi pi-chart-line', roles: anyone, arrives: 8 },
  { label: 'Access tokens', story: 'Keys to the gate', to: '/tokens', icon: 'pi pi-key', roles: anyone },
  { label: 'Settings', story: 'Tending the gate', to: '/settings', icon: 'pi pi-cog', roles: ['flock.admin'], arrives: 6 },
]

/** The navigation a person with these roles can use. No role, no navigation. */
export function visibleNavigation(roles: readonly string[]): NavItem[] {
  return navigation.filter((item) => item.roles.some((role) => roles.includes(role)))
}
