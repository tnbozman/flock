import type { EvidenceReport, ReportProduct } from './api/types'

const criticalityRank: Record<string, number> = { critical: 0, high: 1, medium: 2, low: 3 }

/** Late products first (the latest fix first), then by criticality, then by name. */
export function productOrder(a: ReportProduct, b: ReportProduct): number {
  return (
    (b.oldestOverdueDays ?? -1) - (a.oldestOverdueDays ?? -1) ||
    b.overdue - a.overdue ||
    (criticalityRank[a.criticality] ?? 9) - (criticalityRank[b.criticality] ?? 9) ||
    a.name.localeCompare(b.name)
  )
}

function cell(value: string | number | null | undefined): string {
  const text = value === null || value === undefined ? '' : String(value)
  return /[",\n]/.test(text) ? `"${text.replace(/"/g, '""')}"` : text
}

const row = (values: (string | number | null | undefined)[]) => values.map(cell).join(',')

/** The report as CSV for a committee pack: one line per product, then one per check across the period. */
export function reportCsv(report: EvidenceReport, titles: Record<string, string>): string {
  const lines = [
    'Products',
    row(['key', 'name', 'criticality', 'internet facing', 'fixes in window', 'overdue', 'oldest overdue days', 'no fix', 'accepted', 'unsupported']),
    ...[...report.products]
      .sort(productOrder)
      .map((p) =>
        row([
          p.key,
          p.name,
          p.criticality,
          p.internetFacing ? 'yes' : 'no',
          p.checks['supplychain.app.fixes_in_window'] ?? '',
          p.overdue,
          p.oldestOverdueDays,
          p.noFix,
          p.accepted,
          p.unsupported,
        ]),
      ),
    '',
    `Checks ${report.from} to ${report.to}`,
    row(['check', 'title', 'days passed', 'days failed', 'days manual', 'last failed']),
    ...report.checks.map((c) => row([c.id, titles[c.id] ?? c.id, c.passed, c.failed, c.manual, c.lastFailed])),
    '',
  ]
  return lines.join('\n')
}
