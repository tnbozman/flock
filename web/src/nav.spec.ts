import { describe, expect, it } from 'vitest'
import { navigation, visibleNavigation } from './nav'
import type { Permission } from './api/types'

const labels = (permissions: Permission[]) => visibleNavigation(permissions).map((item) => item.label)

describe('navigation', () => {
  it('shows nothing without a flock role', () => {
    expect(labels([])).toEqual([])
  })

  it('keeps review for team leads', () => {
    expect(labels(['flock.read'])).not.toContain('Review')
    expect(labels(['flock.read', 'flock.request', 'flock.review'])).toContain('Review')
  })

  it('lets developers ask for packages but not review them', () => {
    expect(labels(['flock.read', 'flock.request'])).toEqual(expect.arrayContaining(['Overview', 'Requests']))
    expect(labels(['flock.read', 'flock.request'])).not.toContain('Review')
  })

  it('shows advisories to everyone, as a live screen', () => {
    const advisories = visibleNavigation(['flock.read']).find((item) => item.label === 'Advisories')
    expect(advisories?.arrives).toBeUndefined()
  })

  it('lets anyone with a role manage their access tokens', () => {
    expect(labels(['flock.read'])).toContain('Access tokens')
  })

  it('keeps settings for admins and keys and vaults for super admins', () => {
    expect(labels(['flock.read', 'flock.review'])).not.toContain('Settings')
    expect(labels(['flock.read', 'flock.administer'])).toContain('Settings')
    expect(labels(['flock.read', 'flock.administer'])).not.toContain('Keys and vaults')
    expect(labels(['flock.read', 'flock.administer', 'flock.manage-secrets'])).toContain('Keys and vaults')
  })

  it('brings settings and keys and vaults to life in sprint 7', () => {
    const live = visibleNavigation(['flock.read', 'flock.administer', 'flock.manage-secrets']).filter((item) => item.arrives === undefined)
    expect(live.map((item) => item.label)).toEqual(expect.arrayContaining(['Settings', 'Keys and vaults']))
  })

  it('brings insights to everyone and the audit trail to cyber leads and admins in sprint 10', () => {
    const insights = visibleNavigation(['flock.read']).find((item) => item.label === 'Insights')
    expect(insights?.arrives).toBeUndefined()
    expect(labels(['flock.read', 'flock.request'])).not.toContain('Audit trail')
    expect(labels(['flock.read', 'flock.audit'])).toContain('Audit trail')
    expect(navigation.every((item) => item.arrives === undefined)).toBe(true)
  })

  it('shows groups to everyone and evidence to those who collect or govern it in sprint 12', () => {
    expect(labels(['flock.read'])).toContain('Groups')
    expect(labels(['flock.read', 'flock.request'])).not.toContain('Evidence')
    expect(labels(['flock.evidence'])).toEqual(['Evidence'])
  })
})
