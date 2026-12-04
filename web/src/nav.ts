import type { Permission } from './api/types'

export interface NavItem {
  label: string
  /** The flock's name for it, shown as a hint. */
  story: string
  to: string
  icon: string
  /** Shown when the person has this permission (see FlockPolicies in the API). */
  needs: Permission
  /** The sprint that brings it to life; undefined once it's live. */
  arrives?: number
}

export const navigation: NavItem[] = [
  { label: 'Overview', story: 'The flock at a glance', to: '/', icon: 'pi pi-home', needs: 'flock.read' },
  { label: 'Packages', story: 'The fold', to: '/packages', icon: 'pi pi-box', needs: 'flock.read' },
  { label: 'Requests', story: 'New arrivals', to: '/requests', icon: 'pi pi-inbox', needs: 'flock.request' },
  { label: 'Review', story: 'Who joins the flock', to: '/review', icon: 'pi pi-check-square', needs: 'flock.review' },
  { label: 'Advisories', story: 'The sick pen', to: '/advisories', icon: 'pi pi-shield', needs: 'flock.read' },
  { label: 'Insights', story: 'The health of the herd', to: '/insights', icon: 'pi pi-chart-line', needs: 'flock.read' },
  { label: 'Groups', story: 'Pens within the fold', to: '/groups', icon: 'pi pi-sitemap', needs: 'flock.read' },
  { label: 'Evidence', story: 'Proof of care', to: '/evidence', icon: 'pi pi-verified', needs: 'flock.evidence' },
  { label: 'Audit trail', story: 'The shepherd’s log', to: '/audit', icon: 'pi pi-history', needs: 'flock.audit' },
  { label: 'Access tokens', story: 'Keys to the gate', to: '/tokens', icon: 'pi pi-key', needs: 'flock.read' },
  { label: 'Settings', story: 'Tending the gate', to: '/settings', icon: 'pi pi-cog', needs: 'flock.administer' },
  { label: 'Keys and vaults', story: 'The shepherd’s keys', to: '/vault', icon: 'pi pi-lock', needs: 'flock.manage-secrets' },
]

/** The navigation a person with these permissions can use. No role, no navigation. */
export function visibleNavigation(permissions: readonly string[]): NavItem[] {
  return navigation.filter((item) => permissions.includes(item.needs))
}
