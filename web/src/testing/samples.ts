import type { Group, ItemEvidence, RequestDetail, RequestItem, RequestSummary } from '../api/types'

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
