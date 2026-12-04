import type { EvidenceReport, Group, ItemEvidence, RequestDetail, RequestItem, RequestSummary } from '../api/types'

export function summary(overrides: Partial<RequestSummary> = {}): RequestSummary {
  return {
    id: '11111111-1111-1111-1111-111111111111',
    ecosystem: 'npm',
    project: 'payments-web',
    justification: 'Pads the receipts.',
    requestedById: 'keycloak:dev',
    requestedByName: 'Dana Dev',
    submittedAt: new Date().toISOString(),
    status: 'Pending',
    totalCount: 2,
    toReviewCount: 1,
    blockedCount: 0,
    ...overrides,
  }
}

export function item(name: string, version: string, verdict: RequestItem['verdict'], overrides: Partial<RequestItem> = {}): RequestItem {
  return { name, version, purl: `pkg:npm/${name}@${version}`, integrity: 'sha512-x', direct: true, development: false, verdict, ...overrides }
}

export function detail(overrides: Partial<RequestDetail> = {}, items?: RequestItem[]): RequestDetail {
  return {
    summary: summary(),
    items: items ?? [item('left-pad', '1.3.0', 'New'), item('@types/node', '22.2.0', 'InFlock', { direct: false, development: true })],
    skipped: [],
    ...overrides,
  }
}

/** What the vet check found on a version with a known-exploited advisory. */
export function redEvidence(): ItemEvidence {
  return {
    tier: 'Red',
    lane: 'SameLineage',
    signals: [
      { code: 'same-lineage', level: 'Green', message: 'left-pad 1.2.0 is in the flock, from the same publisher.' },
      { code: 'advisory.severe', level: 'Red', message: 'GHSA-f1ck-kev0-0001 (known exploited, high): left-pad pads forever.' },
    ],
    advisories: [
      {
        id: 'GHSA-f1ck-kev0-0001',
        summary: 'left-pad pads forever.',
        severity: 'High',
        malicious: false,
        knownExploited: true,
        epss: 0.42,
        fixedIn: ['1.2.0'],
        url: 'https://osv.dev/vulnerability/GHSA-f1ck-kev0-0001',
        severe: true,
      },
    ],
    hasProvenance: false,
    installScripts: [],
  }
}

/** A group, an application unless told otherwise. */
export function group(key: string, overrides: Partial<Group> = {}): Group {
  return {
    key,
    name: key[0]!.toUpperCase() + key.slice(1),
    kind: 'application',
    parent: null,
    owner: null,
    criticality: 'high',
    internetFacing: false,
    environments: [],
    projects: [],
    repositories: [],
    allProjects: [],
    canManage: false,
    updatedBy: 'Ada Admin',
    updatedAt: new Date().toISOString(),
    ...overrides,
  }
}

/** A month's board report: Payments has a fix three days late; Cards is fine but carries an accepted risk. */
export function sampleReport(overrides: Partial<EvidenceReport> = {}): EvidenceReport {
  return {
    schema: 'flock.evidence.report/v1',
    instance: 'flock',
    from: '2026-11-01',
    to: '2026-11-30',
    scope: { kind: 'enterprise', key: null, name: null },
    generatedAt: '2026-12-01T08:00:00Z',
    continuity: { expected: 30, sealed: 30, missing: [], brokenLinks: [] },
    checks: [
      { id: 'supplychain.gate.hash_verified', passed: 29, failed: 1, manual: 0, lastFailed: '2026-11-14', lastFailedObservation: '1 download did not match its approved hash.' },
      { id: 'supplychain.egress.bypass_blocked', passed: 0, failed: 0, manual: 30, lastFailed: null, lastFailedObservation: null },
    ],
    totals: { requestsSubmitted: 42, treesApprovedByPolicy: 30, treesApprovedByPeople: 10 },
    days: [],
    portfolio: { applications: 2, withinWindow: 1, overdue: 1, oldestOverdueDays: 3, acceptedByCriticality: { low: 1 } },
    products: [
      {
        key: 'cards',
        name: 'Cards, the app',
        portfolio: 'retail',
        criticality: 'low',
        internetFacing: false,
        source: 'lockfile',
        checks: { 'supplychain.app.fixes_in_window': 'pass' },
        overdue: 0,
        inWindow: 0,
        noFix: 0,
        accepted: 1,
        unsupported: 1,
        oldestOverdueDays: null,
      },
      {
        key: 'payments',
        name: 'Payments',
        portfolio: 'retail',
        criticality: 'high',
        internetFacing: true,
        source: 'sbom',
        checks: { 'supplychain.app.fixes_in_window': 'fail' },
        overdue: 1,
        inWindow: 0,
        noFix: 0,
        accepted: 0,
        unsupported: 0,
        oldestOverdueDays: 3,
      },
    ],
    productsUnavailable: null,
    ...overrides,
  }
}
