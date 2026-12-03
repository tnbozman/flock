import { describe, expect, it } from 'vitest'
import { routeAccess } from './access'
import type { UserProfile } from './api/types'

const person = (permissions: UserProfile['permissions']): UserProfile => ({
  id: '1',
  displayName: 'Dana Developer',
  provider: 'keycloak',
  roles: ['flock.developer'],
  permissions,
  warnings: [],
})

describe('route access', () => {
  it('lets anyone open a public page', () => {
    expect(routeAccess({ public: true }, '/signin', null)).toBe(true)
  })

  it('sends someone signed out to sign in, and back where they were heading', () => {
    expect(routeAccess({}, '/packages?q=left', null)).toEqual({ path: '/signin', query: { returnTo: '/packages?q=left' } })
  })

  it('lets a signed-in person open a page their role allows', () => {
    expect(routeAccess({ needs: 'flock.request' }, '/requests', person(['flock.read', 'flock.request']))).toBe(true)
    expect(routeAccess({}, '/', person([]))).toBe(true)
  })

  it("tells a person when a page isn't for their role, instead of quietly sending them home", () => {
    expect(routeAccess({ needs: 'flock.review' }, '/review', person(['flock.read', 'flock.request']))).toEqual({
      path: '/denied',
      query: { from: '/review', needs: 'flock.review' },
    })
  })
})
