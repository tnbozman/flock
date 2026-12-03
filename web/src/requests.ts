import type { ItemVerdict, Lane, RequestItem, RequestStatus, RequestSummary, Tier } from './api/types'

export interface Label {
  label: string
  severity: 'success' | 'warn' | 'danger' | 'secondary' | 'info'
  icon: string
}

/** How each request status reads. */
export const requestStatuses: Record<RequestStatus, Label> = {
  Pending: { label: 'Waiting for review', severity: 'info', icon: 'pi pi-clock' },
  Approved: { label: 'Approved', severity: 'success', icon: 'pi pi-check-circle' },
  Rejected: { label: 'Rejected', severity: 'danger', icon: 'pi pi-ban' },
  AlreadyInFlock: { label: 'Already in the flock', severity: 'secondary', icon: 'pi pi-check' },
}

/** How each version in a requested tree reads: plainly, then what it means for the decision. */
export const verdicts: Record<ItemVerdict, Label & { story: string }> = {
  New: { label: 'New', story: 'Needs a decision', severity: 'info', icon: 'pi pi-plus-circle' },
  PreviouslyRejected: { label: 'Rejected before', story: 'Needs a fresh decision', severity: 'warn', icon: 'pi pi-replay' },
  InFlock: { label: 'In the flock', story: 'Already approved', severity: 'secondary', icon: 'pi pi-check' },
  Quarantined: { label: 'Quarantined', story: 'Only a vet check can release it', severity: 'danger', icon: 'pi pi-exclamation-triangle' },
  MissingUpstream: { label: 'Missing upstream', story: "Upstream doesn't have it", severity: 'danger', icon: 'pi pi-question-circle' },
  HashMismatch: { label: 'Hash mismatch', story: "Upstream serves different bytes from the lockfile's", severity: 'danger', icon: 'pi pi-shield' },
}

/** How each tier reads: who it needs. */
export const tiers: Record<Tier, Label & { story: string }> = {
  Green: { label: 'Green', story: 'Joins on its own', severity: 'success', icon: 'pi pi-check-circle' },
  Amber: { label: 'Amber', story: 'A team lead decides', severity: 'warn', icon: 'pi pi-eye' },
  Red: { label: 'Red', story: "Needs a cyber lead's risk assessment first", severity: 'danger', icon: 'pi pi-exclamation-circle' },
}

/** How each lane reads. */
export const lanes: Record<Lane, string> = {
  SameLineage: 'Same lineage',
  TrustedScope: 'Trusted scope',
  NewPackage: 'New package',
  MajorOrPublisherChange: 'New major or publisher',
}

/** Red versions in a tree: each needs a cyber lead's assessment before the tree can be approved. */
export function needingAssessment(items: RequestItem[]): RequestItem[] {
  return items.filter((i) => i.evidence?.tier === 'Red')
}

/** Versions a reviewer decides on. */
export function toDecide(items: RequestItem[]): RequestItem[] {
  return items.filter((i) => i.verdict === 'New' || i.verdict === 'PreviouslyRejected')
}

/** Versions that stop the tree being approved. */
export function blocking(items: RequestItem[]): RequestItem[] {
  return items.filter((i) => i.verdict === 'Quarantined' || i.verdict === 'MissingUpstream' || i.verdict === 'HashMismatch')
}

/** One line on what a request brings, as the PR comment in the mocks puts it. */
export function describeRequest(r: Pick<RequestSummary, 'totalCount' | 'toReviewCount' | 'blockedCount'>): string {
  const parts = [`${r.totalCount} ${r.totalCount === 1 ? 'version' : 'versions'}`]
  const known = r.totalCount - r.toReviewCount - r.blockedCount
  if (r.toReviewCount) parts.push(`${r.toReviewCount} new`)
  if (known) parts.push(`${known} already in the flock`)
  if (r.blockedCount) parts.push(`${r.blockedCount} blocked`)
  return parts.join(' · ')
}

/** A package URL with a version, as an alternative must be. */
export function isExactPurl(value: string): boolean {
  return /^pkg:[a-z0-9.+-]+\/.+@.+$/i.test(value.trim())
}

/** How long ago, in words, from an ISO time. */
export function ago(iso: string, now: Date = new Date()): string {
  const minutes = Math.max(0, Math.round((now.getTime() - new Date(iso).getTime()) / 60000))
  if (minutes < 1) return 'just now'
  if (minutes < 60) return `${minutes} m ago`
  const hours = Math.floor(minutes / 60)
  if (hours < 24) return `${hours} h ${minutes % 60} m ago`
  const days = Math.floor(hours / 24)
  return `${days} ${days === 1 ? 'day' : 'days'} ago`
}
