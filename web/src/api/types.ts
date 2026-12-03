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
  /** What the roles allow, decided by the API (FlockPolicies.Grants). */
  permissions: Permission[]
  warnings: string[]
}

export type FlockRole =
  | 'flock.super-admin'
  | 'flock.admin'
  | 'flock.team-lead'
  | 'flock.cyber-lead'
  | 'flock.developer'
  | 'flock.reader'

export type Permission =
  | 'flock.read'
  | 'flock.request'
  | 'flock.review'
  | 'flock.assess'
  | 'flock.administer'
  | 'flock.manage-secrets'

export type PackageState = 'Unknown' | 'Approved' | 'Quarantined' | 'MissingUpstream' | 'Rejected'

/** Where a package version stands, from GET /api/v1/status. */
export interface PackageStatus {
  purl: string
  state: PackageState
  reason?: string | null
  newerVersionsHeldBack: { version: string; state: PackageState }[]
  alternatives: string[]
  pendingRequestId?: string | null
  /** When a cyber lead's acceptance that let it in runs out. */
  riskAcceptedUntil?: string | null
  decision?: { by: string; at: string; requestId?: string | null } | null
}

/** One version in the fold, from GET /api/v1/packages. */
export interface PackageVersionView {
  ecosystem: string
  name: string
  version: string
  state: PackageState
  reason?: string | null
  alternative?: string | null
  decidedBy?: string | null
  updatedAt: string
  requestId?: string | null
  riskAcceptedUntil?: string | null
}

/** One row of a package's audit log, from GET /api/v1/packages/history. */
export interface HistoryEntry {
  version: string
  from: PackageState
  to: PackageState
  reason: string
  alternative?: string | null
  by: string
  at: string
  requestId?: string | null
}

export type RequestStatus = 'Pending' | 'Approved' | 'Rejected' | 'AlreadyInFlock'

export type ItemVerdict = 'InFlock' | 'New' | 'PreviouslyRejected' | 'Quarantined' | 'MissingUpstream' | 'HashMismatch'

/** A request in a list. */
export interface RequestSummary {
  id: string
  ecosystem: string
  project: string
  justification: string
  requestedById: string
  requestedByName: string
  submittedAt: string
  status: RequestStatus
  totalCount: number
  toReviewCount: number
  blockedCount: number
  /** The highest tier among versions waiting for a decision; null when none are. */
  tier?: Tier | null
  /** Red versions, which need a cyber lead's risk assessment before anyone can approve. */
  needsAssessmentCount?: number
}

/** Green joins on its own; amber needs a team lead; red needs a cyber lead's assessment first. */
export type Tier = 'Green' | 'Amber' | 'Red'

export type Lane = 'SameLineage' | 'TrustedScope' | 'NewPackage' | 'MajorOrPublisherChange'

/** One piece of evidence about a version, and the tier it points to on its own. */
export interface Signal {
  code: string
  level: Tier
  message: string
}

/** An advisory affecting a requested version, as the vet check saw it. */
export interface ItemAdvisory {
  id: string
  summary: string
  severity: string
  malicious: boolean
  knownExploited: boolean
  epss?: number | null
  fixedIn: string[]
  url: string
  severe: boolean
  acceptedBy?: string | null
  acceptedUntil?: string | null
}

/** Everything the vet check found about a version waiting for a decision. */
export interface ItemEvidence {
  tier: Tier
  lane: Lane
  signals: Signal[]
  advisories: ItemAdvisory[]
  publisher?: string | null
  previousVersion?: string | null
  previousPublisher?: string | null
  publishedAt?: string | null
  hasProvenance: boolean
  installScripts: string[]
  resemblesPopular?: string | null
}

export type AdvisorySeverity = 'Unknown' | 'Low' | 'Moderate' | 'High' | 'Critical'

/** An advisory on a version, from GET /api/v1/advisories. */
export interface Advisory {
  id: string
  aliases: string[]
  summary: string
  severity: AdvisorySeverity
  malicious: boolean
  knownExploited: boolean
  epss?: number | null
  fixedIn: string[]
  url: string
  severe: boolean
  accepted?: { assessmentId: string; by: string; until: string } | null
}

export interface VersionAdvisories {
  name: string
  version: string
  advisories: Advisory[]
}

/** What a scan of the flock found, from POST /api/v1/advisories/scan. */
export interface ScanResult {
  checked: number
  affected: { purl: string; advisoryIds: string[]; severe: boolean; quarantined: boolean }[]
  quarantined: number
}

/** A cyber lead's risk assessment, from /api/v1/assessments. */
export interface Assessment {
  id: string
  purl: string
  advisoryIds: string[]
  rationale: string
  assessedBy: string
  at: string
  expiresAt: string
  live: boolean
}

/** One version in a requested tree. */
export interface RequestItem {
  name: string
  version: string
  purl: string
  integrity?: string | null
  direct: boolean
  development: boolean
  verdict: ItemVerdict
  note?: string | null
  /** What the vet check found, for versions waiting for a decision. */
  evidence?: ItemEvidence | null
}

/** A request with its tree, from GET /api/v1/requests/{id}. */
export interface RequestDetail {
  summary: RequestSummary
  items: RequestItem[]
  skipped: string[]
  decidedById?: string | null
  decidedByName?: string | null
  decidedAt?: string | null
  decisionReason?: string | null
}

/** A personal access token, without its value. */
export interface AccessToken {
  id: string
  name: string
  prefix: string
  createdAt: string
  expiresAt: string
  lastUsedAt?: string | null
  revokedAt?: string | null
}

/** A token just created: the only time its value is shown. */
export interface CreatedAccessToken {
  id: string
  name: string
  prefix: string
  expiresAt: string
  token: string
}
