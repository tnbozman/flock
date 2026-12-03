import type { RequestDetail, RequestItem, RequestSummary } from '../api/types'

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
