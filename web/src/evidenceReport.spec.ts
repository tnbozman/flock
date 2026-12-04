import { describe, expect, it } from 'vitest'
import { productOrder, reportCsv } from './evidenceReport'
import { sampleReport } from './testing/samples'

describe('the board report', () => {
  it('puts late products first, then by criticality', () => {
    const report = sampleReport()
    expect([...report.products].sort(productOrder).map((p) => p.key)).toEqual(['payments', 'cards'])
  })

  it('writes the products and the checks as CSV, quoting what needs it', () => {
    const csv = reportCsv(sampleReport(), { 'supplychain.gate.hash_verified': 'Every download matched its approved hash' })

    expect(csv.split('\n')).toEqual([
      'Products',
      'key,name,criticality,internet facing,fixes in window,overdue,oldest overdue days,no fix,accepted,unsupported',
      'payments,Payments,high,yes,fail,1,3,0,0,0',
      'cards,"Cards, the app",low,no,pass,0,,0,1,1',
      '',
      'Checks 2026-11-01 to 2026-11-30',
      'check,title,days passed,days failed,days manual,last failed',
      'supplychain.gate.hash_verified,Every download matched its approved hash,29,1,0,2026-11-14',
      'supplychain.egress.bypass_blocked,supplychain.egress.bypass_blocked,0,0,30,',
      '',
    ])
  })
})
