import { describe, expect, it } from 'vitest'
import type { RouteRecordRaw } from 'vue-router'
import { routes } from './router'

const shell = routes.find((r) => r.path === '/')!
const page = (path: string): RouteRecordRaw => shell.children!.find((r) => r.path === path)!

describe('routes', () => {
  it('guards every page that reads the flock, so a person with no role is told rather than shown errors', () => {
    for (const path of ['packages', 'requests/:id', 'advisories', 'tokens']) {
      expect(page(path).meta?.needs, path).toBe('flock.read')
    }
  })

  it('keeps the overview, the denied page and not-found open to anyone signed in', () => {
    for (const path of ['', 'denied', ':rest(.*)*']) {
      expect(page(path).meta?.needs, path).toBeUndefined()
    }
  })
})
