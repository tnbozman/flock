import { describe, expect, it } from 'vitest'
import type { RequestItem } from './api/types'
import { ago, blocking, describeRequest, isExactPurl, toDecide } from './requests'

const item = (verdict: RequestItem['verdict']): RequestItem => ({
  name: 'x',
  version: '1.0.0',
  purl: 'pkg:npm/x@1.0.0',
  direct: false,
  development: false,
  verdict,
})

describe('requests', () => {
  it('sums up a tree the way a reviewer reads it', () => {
    expect(describeRequest({ totalCount: 9, toReviewCount: 1, blockedCount: 0 })).toBe('9 versions · 1 new · 8 already in the flock')
    expect(describeRequest({ totalCount: 1, toReviewCount: 0, blockedCount: 1 })).toBe('1 version · 1 blocked')
  })

  it('knows what needs a decision and what blocks one', () => {
    const items = [item('New'), item('PreviouslyRejected'), item('InFlock'), item('HashMismatch'), item('Quarantined')]

    expect(toDecide(items).map((i) => i.verdict)).toEqual(['New', 'PreviouslyRejected'])
    expect(blocking(items).map((i) => i.verdict)).toEqual(['HashMismatch', 'Quarantined'])
  })

  it('accepts only exact package versions as alternatives', () => {
    expect(isExactPurl('pkg:npm/recharts@2.15.1')).toBe(true)
    expect(isExactPurl('pkg:npm/recharts')).toBe(false)
    expect(isExactPurl('recharts')).toBe(false)
  })

  it('says how long a request has waited', () => {
    const now = new Date('2026-12-03T10:00:00Z')
    expect(ago('2026-12-03T09:38:00Z', now)).toBe('22 m ago')
    expect(ago('2026-12-03T07:50:00Z', now)).toBe('2 h 10 m ago')
    expect(ago('2026-12-01T10:00:00Z', now)).toBe('2 days ago')
  })
})
