import { describe, expect, it } from 'vitest'
import { visibleNavigation } from './nav'

const labels = (roles: string[]) => visibleNavigation(roles).map((item) => item.label)

describe('navigation', () => {
  it('shows nothing without a flock role', () => {
    expect(labels([])).toEqual([])
  })

  it('keeps review for reviewers', () => {
    expect(labels(['flock.reader'])).not.toContain('Review')
    expect(labels(['flock.reviewer'])).toContain('Review')
  })

  it('lets requesters ask for packages but not review them', () => {
    expect(labels(['flock.requester'])).toEqual(expect.arrayContaining(['Overview', 'Requests']))
    expect(labels(['flock.requester'])).not.toContain('Review')
  })

  it('brings the sprint 3 screens to life', () => {
    const live = visibleNavigation(['flock.reviewer']).filter((item) => item.arrives === undefined).map((item) => item.label)
    expect(live).toEqual(expect.arrayContaining(['Packages', 'Requests', 'Review', 'Access tokens']))
  })

  it('lets anyone with a role manage their access tokens', () => {
    expect(labels(['flock.reader'])).toContain('Access tokens')
  })

  it('keeps settings for admins', () => {
    expect(labels(['flock.reviewer'])).not.toContain('Settings')
    expect(labels(['flock.admin'])).toContain('Settings')
  })
})
