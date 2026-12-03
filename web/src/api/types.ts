/** A sign-in option, from GET /api/v1/auth/providers. */
export interface SignInProvider {
  name: string
  displayName: string
  kind: 'keycloak' | 'entra' | 'oidc'
  authority: string
  clientId: string
  scopes: string[]
}

/** The signed-in person, from GET /api/v1/me. */
export interface UserProfile {
  id: string
  displayName: string
  email?: string | null
  provider: string
  roles: FlockRole[]
  warnings: string[]
}

export type FlockRole = 'flock.reader' | 'flock.requester' | 'flock.reviewer' | 'flock.assessor' | 'flock.admin'

export type PackageState = 'Unknown' | 'Approved' | 'Quarantined' | 'MissingUpstream' | 'Rejected'

/** Where a package version stands, from GET /api/v1/status. */
export interface PackageStatus {
  purl: string
  state: PackageState
  reason?: string | null
}
