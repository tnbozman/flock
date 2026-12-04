import { describe, expect, it } from 'vitest'
import { applicationsByProject, groupTree, splitList } from './groups'
import { group } from './testing/samples'

describe('groups', () => {
  it('names every application a project is in, even a shared one', () => {
    const map = applicationsByProject([
      group('payments', { projects: ['payments-api', 'shared-lib'] }),
      group('cards', { projects: ['shared-lib'] }),
      group('retail', { kind: 'portfolio' }),
    ])
    expect(map.get('shared-lib')).toEqual(['Cards', 'Payments'])
    expect(map.get('payments-api')).toEqual(['Payments'])
  })

  it('orders groups as a tree: each portfolio, then what sits in it', () => {
    const tree = groupTree([
      group('cards', { parent: 'retail' }),
      group('retail', { kind: 'portfolio' }),
      group('payments-bu', { kind: 'portfolio', parent: 'retail' }),
      group('payments', { parent: 'payments-bu' }),
      group('loose'),
    ])
    expect(tree.map((t) => `${t.depth}:${t.group.key}`)).toEqual(['0:retail', '1:payments-bu', '2:payments', '1:cards', '0:loose'])
  })

  it('splits lists by line or comma', () => {
    expect(splitList('a, b\n\nc\na')).toEqual(['a', 'b', 'c'])
  })
})
