import type { Permission, UserProfile } from './api/types'

export interface AccessMeta {
  public?: boolean
  needs?: Permission
}

export type AccessDecision = true | { path: string; query: Record<string, string> }

/**
 * Who may open a page. Public pages are open; everything else needs a signed-in person, and a page
 * that names a permission needs a role that grants it. A person without it is told so on the
 * denied page, with the page they tried and what it needs, rather than sent home without a word.
 * The API enforces the same rules; this only keeps people from screens that would refuse them.
 */
export function routeAccess(meta: AccessMeta, fullPath: string, profile: UserProfile | null): AccessDecision {
  if (meta.public) return true
  if (!profile) return { path: '/signin', query: { returnTo: fullPath } }
  if (meta.needs && !profile.permissions.includes(meta.needs)) return { path: '/denied', query: { from: fullPath, needs: meta.needs } }
  return true
}

/** Which roles grant each permission, mirroring FlockPolicies.Grants in the API, for telling people whom to ask. */
export const grantedBy: Record<Permission, string[]> = {
  'flock.read': ['flock.reader', 'flock.developer', 'flock.team-lead', 'flock.cyber-lead', 'flock.admin', 'flock.super-admin'],
  'flock.request': ['flock.developer', 'flock.team-lead'],
  'flock.review': ['flock.team-lead'],
  'flock.assess': ['flock.cyber-lead'],
  'flock.count': ['flock.cyber-lead', 'flock.admin', 'flock.super-admin'],
  'flock.administer': ['flock.admin', 'flock.super-admin'],
  'flock.audit': ['flock.cyber-lead', 'flock.admin', 'flock.super-admin'],
  'flock.manage-secrets': ['flock.super-admin'],
  'flock.evidence': ['flock.cyber-lead', 'flock.admin', 'flock.super-admin', 'flock.evidence-collector'],
  // CI workload identities hold it too, by their repository, without a role.
  'flock.sbom.write': ['flock.team-lead', 'flock.admin', 'flock.super-admin'],
  // Agent tokens with the note scope hold it too.
  'flock.note': ['flock.developer', 'flock.team-lead', 'flock.cyber-lead'],
}
