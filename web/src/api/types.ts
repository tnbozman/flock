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
  /** The teams the person is in, provisioned from the identity provider. */
  teams?: TeamRef[]
}

/** A team, as a person or request refers to it. */
export interface TeamRef {
  id: string
  name: string
}

export type FlockRole =
  | 'flock.super-admin'
  | 'flock.admin'
  | 'flock.team-lead'
  | 'flock.cyber-lead'
  | 'flock.developer'
  | 'flock.reader'
  | 'flock.evidence-collector'

export type Permission =
  | 'flock.read'
  | 'flock.request'
  | 'flock.review'
  | 'flock.assess'
  | 'flock.count'
  | 'flock.administer'
  | 'flock.audit'
  | 'flock.manage-secrets'
  | 'flock.evidence'
  | 'flock.sbom.write'
  | 'flock.note'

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
  /** The team the request is for; its team leads decide it. */
  teamId?: string | null
  teamName?: string | null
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
  /** For an image: the packages inside it the advisory is in, with the version that fixes each. */
  in?: string[]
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
  /** Whose draft it started from, such as "Dana (agent: flock-agent)", when the cyber lead started from one. */
  draftedBy?: string | null
  /** True when the cyber lead recorded the draft unchanged; false when they changed it. */
  asDrafted?: boolean | null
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
  /**
   * For a version of several files (Maven), the files flock hashed itself and approves it with: one
   * line per file, `name sha256:<hex> sha1:<hex>`.
   */
  files?: string | null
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
  /** True for an agent token: it reads, and asks for packages or adds notes if its scopes say so. It never decides. */
  agent?: boolean
  /** An agent token's scopes: read, request, note. */
  scopes?: AgentScope[] | null
}

/** What an agent token may do. There is no scope for approving, rejecting or assessing: a person always decides. */
export type AgentScope = 'read' | 'request' | 'note'

/** A note on a request or a package version, from GET /api/v1/notes. Plain text; it advises and decides nothing. */
export interface Note {
  id: string
  requestId?: string | null
  purl?: string | null
  text: string
  evidence: string[]
  authorId: string
  /** The person or team who wrote it, or whom the agent acts for. */
  authorName: string
  /** True when an agent wrote it through an agent token. */
  agent: boolean
  /** The agent token's name. */
  agentName?: string | null
  createdAt: string
  /** A draft risk assessment for the note's version, for a cyber lead to check, change and record (or not). */
  draft?: AssessmentDraft | null
}

/** A draft risk assessment on a note. flock checked its advisories and limits; it decides nothing. */
export interface AssessmentDraft {
  advisoryIds: string[]
  rationale: string
  days: number
}

/** A file in a version comparison: its size before and after, in bytes. */
export interface FileChange {
  path: string
  before?: number | null
  after?: number | null
}

/** Something in an added or changed file that's worth a look, such as an install script. Never the file's text. */
export interface ContentFinding {
  code: string
  path: string
  detail?: string | null
}

/** One side of a comparison: the archive flock read in memory and checked against its hash. */
export interface ArchiveSummary {
  purl: string
  fileName: string
  integrity: string
  approved: boolean
  files: number
  bytes: number
}

/** What changed inside a package between two versions, from GET /api/v1/compare. */
export interface VersionComparison {
  from: ArchiveSummary
  to: ArchiveSummary
  unchanged: number
  added: FileChange[]
  removed: FileChange[]
  changed: FileChange[]
  findings: ContentFinding[]
  addedCount: number
  removedCount: number
  changedCount: number
}

/** A token just created: the only time its value is shown. */
export interface CreatedAccessToken {
  id: string
  name: string
  prefix: string
  expiresAt: string
  token: string
  scopes?: AgentScope[] | null
}

/** One notification, from GET /api/v1/notifications. */
export interface NotificationView {
  id: string
  kind: 'quarantined' | 'lost' | 'request-approved' | 'request-rejected' | 'request-waiting' | 'upstream-changed' | 'watch-failing' | string
  title: string
  body: string
  /** Where to look: a path in flock, or a full URL. */
  link?: string | null
  subject: string
  createdAt: string
  read: boolean
  /** Sent to a role the person holds, rather than to them. */
  forRole: boolean
}

/** A person's notifications and how many are unread. */
export interface Inbox {
  items: NotificationView[]
  unread: number
}

/** The hourly watch over the advisory feeds, from GET /api/v1/advisories/watch. */
export interface WatchStatus {
  enabled: boolean
  /** A TimeSpan, such as "01:00:00". */
  interval: string
  lastRunAt?: string | null
  lastResult?: ScanResult | null
  failingSince?: string | null
  failure?: string | null
}

/** What a head count found, from /api/v1/head-count. */
export interface HeadCountResult {
  startedAt: string
  finishedAt: string
  by: string
  checked: number
  /** Versions upstream no longer has: lost sheep. */
  lost: string[]
  /** Versions whose upstream files no longer match their approval. */
  changed: string[]
  unreachable: string[]
  /** Why the count stopped short of marking anything, when it did. */
  halted?: string | null
}

/** A team in GET /api/v1/teams. */
export interface TeamSummary {
  id: string
  name: string
  externalId?: string | null
  members: number
  createdAt: string
}

export interface TeamMember {
  id: string
  name: string
  email?: string | null
  userName?: string | null
  active: boolean
}

/** A team and its people, from GET /api/v1/teams/{id}. */
export interface TeamDetail {
  id: string
  name: string
  externalId?: string | null
  members: TeamMember[]
  canManageTokens: boolean
}

/** How SCIM provisioning is set up, from GET /api/v1/provisioning. */
export interface ProvisioningStatus {
  scimPath: string
  provider?: string | null
  configured: boolean
  people: number
  teams: number
  liveTokens: number
  lastProvisionedAt?: string | null
}

/** A provisioning token for a SCIM client, without its value. */
export interface ProvisioningToken {
  id: string
  name: string
  prefix: string
  createdBy: string
  createdAt: string
  expiresAt: string
  lastUsedAt?: string | null
  revokedAt?: string | null
}

export interface CreatedProvisioningToken {
  id: string
  name: string
  prefix: string
  expiresAt: string
  token: string
  scimEndpoint: string
}

/** The review policy, from GET /api/v1/settings/review. */
export interface ReviewPolicy {
  autoApproveGreen: boolean
  allowSelfApproval: boolean
  updatedBy?: string | null
  updatedAt?: string | null
}

/** How a fix path gets a version out of the sick pen. */
export type FixKind = 'NothingToFix' | 'Upgrade' | 'Rebuild' | 'Remove' | 'NoFixYet'

/** Where the fixing version stands in the flock. */
export type FixStanding = 'InFlock' | 'Requested' | 'NotRequested' | 'Blocked'

/** How exposed the projects using a version are. */
export type Reachability = 'Unknown' | 'DevelopmentOnly' | 'Transitive' | 'Direct'

/** An open advisory and what fixes it. */
export interface FixedAdvisory {
  id: string
  severe: boolean
  fixedIn?: string | null
  in: string[]
}

/** GET /api/v1/advisories/fix-path?purl=: the way out of the sick pen for one version. */
export interface FixPath {
  purl: string
  kind: FixKind
  summary: string
  command?: string | null
  target?: string | null
  standing?: FixStanding | null
  reachability: Reachability
  reachabilityNote: string
  projects: string[]
  advisories: FixedAdvisory[]
}

/** Requests in the dashboard's window, from GET /api/v1/insights/dashboard. */
export interface RequestTotals {
  submitted: number
  approved: number
  autoApproved: number
  rejected: number
  pending: number
  medianHoursToDecision: number | null
  autoApprovalRate: number | null
}

export interface EcosystemTotals {
  ecosystem: string
  submitted: number
  approved: number
  rejected: number
  pending: number
  medianHoursToDecision: number | null
}

export interface SafetyTotals {
  quarantined: number
  riskAccepted: number
  lostSheep: number
  integrityMismatches: number
  watchFailures: number
  scans: number
  headCounts: number
}

/** The health of the herd, built from flock's events. */
export interface Dashboard {
  days: number
  from: string
  to: string
  requests: RequestTotals
  byEcosystem: EcosystemTotals[]
  tiers: Record<'green' | 'amber' | 'red', number>
  topSignals: { code: string; versions: number }[]
  safety: SafetyTotals
  daily: { day: string; submitted: number; approved: number; rejected: number }[]
  highlights: string[]
  /** The group the requests were narrowed to; safety counts stay flock-wide. */
  group?: string | null
}

/** A proposed auto-approval rule, for POST /api/v1/insights/replay. */
export interface ReplayRule {
  tiers: string[]
  ecosystems: string[]
  holdSignals: string[]
  days: number
}

/** A request the rule would have decided differently. */
export interface ReplayCase {
  requestId: string
  ecosystem: string
  project: string
  tier: string | null
  submittedAt: string
  outcome: string
  decidedBy: string | null
  reason: string | null
  versions: string[]
}

export interface ReplayResult {
  rule: ReplayRule
  from: string
  to: string
  considered: number
  wouldAutoApprove: number
  agreedWithPeople: number
  stillPending: number
  wouldHaveLetIn: ReplayCase[]
  wouldSendToReview: ReplayCase[]
  autoApprovedToday: number
  reviewHoursSaved: number
  verdict: string
}

/** One line of the audit trail. */
export interface AuditEntry {
  id: string
  type: string
  source: string
  subject: string
  actor: string
  summary: string
  occurredAt: string
  correlationId: string
  data: unknown
}

export interface AuditPage {
  entries: AuditEntry[]
  next: number | null
}

export type GroupKind = 'application' | 'portfolio'
export type Criticality = 'low' | 'medium' | 'high' | 'critical'

/** A group from GET /api/v1/groups: an application (projects that ship as one product) or a portfolio of them. */
export interface Group {
  key: string
  name: string
  kind: GroupKind
  parent: string | null
  owner: { id: string; name: string } | null
  criticality: Criticality
  internetFacing: boolean
  environments: string[]
  projects: string[]
  repositories: string[]
  /** Its own projects and those of every group nested in it, each once. */
  allProjects: string[]
  /** Whether the signed-in person may change it. */
  canManage: boolean
  updatedBy: string
  updatedAt: string
}

/** What POST and PUT /api/v1/groups take. */
export interface GroupInput {
  key?: string
  name: string
  kind: GroupKind
  parent: string | null
  ownerTeamId: string | null
  criticality: Criticality
  internetFacing: boolean
  environments: string[]
  projects: string[]
  repositories: string[]
}

export type CheckOutcome = 'pass' | 'fail' | 'manual'

/** One governance check, as the evidence API publishes it. */
export interface EvidenceCheck {
  id: string
  outcome: CheckOutcome
  observation: string
  counts: Record<string, number>
}

/** A day's checks from GET /api/v1/evidence/days/{date}/checks (schema flock.evidence.checks/v1). */
export interface EvidenceDay {
  schema: string
  instance: string
  date: string
  scope: { kind: 'enterprise' | 'group' | 'project'; key: string | null }
  policy: { sha256: string | null }
  riskProfile: { sha256: string | null }
  summary: { passed: number; failed: number; manual: number }
  checks: EvidenceCheck[]
  counts: Record<string, number>
  previous?: { date: string; sha256: string } | null
  sealed: boolean
  sha256?: string
  /** On an unsealed result: false while the day is still going. */
  final?: boolean
}

/** A sealed day in the list. */
export interface SealedDay {
  date: string
  sha256: string
  previousSha256: string | null
  passed: number
  failed: number
  changed: boolean
  keyId: string
  sealedAt: string
}

/** GET /api/v1/evidence. */
export interface EvidenceStatus {
  schema: string
  predicateType: string
  instance: string
  retentionDays: number
  signingConfigured: boolean
  signingEphemeral: boolean
  keyId: string | null
  latest: SealedDay | null
}

/** GET /api/v1/evidence/risk-profile. */
export interface RiskProfile {
  live: { sha256: string; document: unknown }
  approved: { sha256: string; approvedBy: string; approvedAt: string; document: unknown } | null
  matches: boolean
}

export type FindingState = 'overdue' | 'in-window' | 'no-fix' | 'accepted'

/** A known vulnerability in what an application ships, and where its patch window stands. */
export interface Finding {
  purl: string
  advisory: string
  aliases: string[]
  summary: string
  severity: 'unknown' | 'low' | 'moderate' | 'high' | 'critical'
  knownExploited: boolean
  malicious: boolean
  fixedIn: string | null
  state: FindingState
  fixAvailableSince: string | null
  due: string | null
  windowHours: number | null
  acceptedUntil: string | null
  environments: string[]
  url: string
}

/** A release recorded from CI's SBOM. flock keeps the current and previous one per environment. */
export interface Release {
  environment: string
  version: string
  sha256: string
  components: number
  unidentified: number
  recordedBy: string
  recordedAt: string
  current: boolean
}

/** GET /api/v1/applications/{key}/status (schema flock.evidence.application/v1). */
export interface ApplicationStatus {
  schema: string
  key: string
  name: string
  criticality: Criticality
  internetFacing: boolean
  environments: string[]
  /** sbom: releases recorded from CI; lockfile: no SBOM yet, judged from the lockfiles flock has seen. */
  source: 'sbom' | 'lockfile'
  evaluatedAt: string
  summary: { passed: number; failed: number; manual: number; overdue: number; inWindow: number; noFix: number; accepted: number }
  checks: EvidenceCheck[]
  releases: Release[]
  findings: Finding[]
  /** Components shipped that are lost upstream or deprecated by their maintainers (absent before sprint 14). */
  unsupported?: UnsupportedComponent[]
}

/** A component shipped that its registry withdrew (lost) or its maintainers deprecated. */
export interface UnsupportedComponent {
  purl: string
  why: 'lost' | 'deprecated'
  detail: string | null
  environments: string[]
}

/** One check across a report's period. */
export interface ReportCheck {
  id: string
  passed: number
  failed: number
  manual: number
  lastFailed: string | null
  lastFailedObservation: string | null
}

/** One product's line in the report. */
export interface ReportProduct {
  key: string
  name: string
  portfolio: string | null
  criticality: Criticality
  internetFacing: boolean
  source: 'sbom' | 'lockfile'
  checks: Record<string, CheckOutcome>
  overdue: number
  inWindow: number
  noFix: number
  accepted: number
  unsupported: number
  oldestOverdueDays: number | null
}

/** GET /api/v1/evidence/report (schema flock.evidence.report/v1). */
export interface EvidenceReport {
  schema: string
  instance: string
  from: string
  to: string
  scope: { kind: 'enterprise' | 'portfolio' | 'application'; key: string | null; name: string | null }
  generatedAt: string
  continuity: { expected: number; sealed: number; missing: string[]; brokenLinks: string[] }
  checks: ReportCheck[]
  totals: Record<string, number>
  days: { date: string; sealed: boolean; passed: number; failed: number; manual: number; failedChecks: string[]; counts: Record<string, number> }[]
  portfolio: { applications: number; withinWindow: number; overdue: number; oldestOverdueDays: number | null; acceptedByCriticality: Record<string, number> }
  products: ReportProduct[]
  productsUnavailable: string | null
}
