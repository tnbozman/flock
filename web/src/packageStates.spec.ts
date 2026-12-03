import { describe, expect, it } from 'vitest'
import { looksLikePurl, packageStates } from './packageStates'

describe('package states', () => {
  it('describe every state the API returns', () => {
    expect(Object.keys(packageStates).sort()).toEqual(['Approved', 'MissingUpstream', 'Quarantined', 'Rejected', 'Unknown'])
  })

  it.each(['pkg:npm/left-pad@1.3.0', 'pkg:npm/%40types/node@22.0.0', 'pkg:nuget/Newtonsoft.Json@13.0.3'])('accepts %s', (purl) => {
    expect(looksLikePurl(purl)).toBe(true)
  })

  it.each(['left-pad', 'pkg:npm/left-pad', 'npm:left-pad@1'])('rejects %s', (purl) => {
    expect(looksLikePurl(purl)).toBe(false)
  })
})
