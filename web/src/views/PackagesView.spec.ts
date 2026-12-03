import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import PackagesView from './PackagesView.vue'
import { fakeFetch, render } from '../testing/fakeFetch'

const now = new Date().toISOString()

describe('packages', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('lists the fold, and opens a package history', async () => {
    fakeFetch({
      'GET /api/v1/packages': [
        { ecosystem: 'npm', name: 'left-pad', version: '1.3.0', state: 'Approved', decidedBy: 'Sam', updatedAt: now, requestId: 'r1' },
        { ecosystem: 'npm', name: 'moment', version: '2.30.1', state: 'Rejected', reason: 'Maintenance mode.', alternative: 'pkg:npm/dayjs@1.11.13', decidedBy: 'Sam', updatedAt: now },
      ],
      'GET /api/v1/packages/history?ecosystem=npm&name=left-pad': [
        { version: '1.3.0', from: 'Unknown', to: 'Approved', reason: 'Request for payments-web', by: 'Sam', at: now, requestId: 'r1' },
      ],
    })
    const { wrapper } = await render(PackagesView)

    expect(wrapper.find('[data-test=versions]').text()).toContain('Use pkg:npm/dayjs@1.11.13 instead.')
    await wrapper.find('[data-test=versions] button').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test=history]').text()).toContain('Request for payments-web')
    wrapper.unmount()
  })

  it('opens on the search a link asked for, such as a lost sheep notification', async () => {
    const calls = fakeFetch({ 'GET /api/v1/packages?q=requests&state=MissingUpstream': [] })
    const { wrapper } = await render(PackagesView, {}, '/?q=requests&state=MissingUpstream')

    expect(calls.map((c) => c.url)).toEqual(['/api/v1/packages?q=requests&state=MissingUpstream'])
    expect((wrapper.find('#package-search').element as HTMLInputElement).value).toBe('requests')
    wrapper.unmount()
  })

  it('searches by name', async () => {
    const calls = fakeFetch({ 'GET /api/v1/packages': [], 'GET /api/v1/packages?q=left': [] })
    const { wrapper } = await render(PackagesView)

    await wrapper.find('#package-search').setValue('left')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(calls.map((c) => c.url)).toContain('/api/v1/packages?q=left')
    expect(wrapper.find('[data-test=none]').exists()).toBe(true)
    wrapper.unmount()
  })

  it('shows how a quarantined version gets out of the sick pen', async () => {
    const purl = 'pkg:npm/left-pad@1.1.3'
    fakeFetch({
      'GET /api/v1/packages?state=Quarantined': [
        { ecosystem: 'npm', name: 'left-pad', version: '1.1.3', state: 'Quarantined', reason: 'GHSA-f1ck-kev0-0001: known exploited.', decidedBy: 'flock watch', updatedAt: now },
      ],
      [`GET /api/v1/advisories/fix-path?purl=${encodeURIComponent(purl)}`]: {
        purl,
        kind: 'Upgrade',
        summary: 'Upgrade to left-pad@1.3.0: it fixes GHSA-f1ck-kev0-0001 and is already in the flock.',
        command: 'npm install left-pad@1.3.0',
        target: 'pkg:npm/left-pad@1.3.0',
        standing: 'InFlock',
        reachability: 'Direct',
        reachabilityNote: 'billing-web depends on it directly and ships it.',
        projects: ['billing-web'],
        advisories: [{ id: 'GHSA-f1ck-kev0-0001', severe: true, fixedIn: '1.2.0', in: [] }],
      },
    })
    const { wrapper } = await render(PackagesView, {}, '/?state=Quarantined')

    const toggle = wrapper.findAll('[data-test=version-row] button').find((b) => b.text() === 'How to get it out')!
    await toggle.trigger('click')
    await flushPromises()

    const fix = wrapper.find('[data-test=fix-path]')
    expect(fix.attributes('data-kind')).toBe('Upgrade')
    expect(fix.find('[data-test=fix-command]').text()).toBe('npm install left-pad@1.3.0')
    expect(fix.text()).toContain('In the flock')
    expect(fix.text()).toContain('Shipped directly')
    expect(fix.text()).toContain('billing-web depends on it directly and ships it.')
    expect(fix.find('[data-test=fix-advisories]').text()).toContain('fixed in 1.2.0')
    wrapper.unmount()
  })

  it('explains an image with nothing to upgrade yet', async () => {
    const purl = 'pkg:oci/docker.io/library/alpine@sha256:abc'
    fakeFetch({
      'GET /api/v1/packages?state=Quarantined': [
        { ecosystem: 'oci', name: 'docker.io/library/alpine', version: 'sha256:abc', state: 'Quarantined', reason: 'CVE-2099-1001', updatedAt: now },
      ],
      [`GET /api/v1/advisories/fix-path?purl=${encodeURIComponent(purl)}`]: {
        purl,
        kind: 'NoFixYet',
        summary: "Nothing fixes CVE-2099-1001 in this image's packages yet.",
        reachability: 'Unknown',
        reachabilityNote: 'No request in flock says which projects run it.',
        projects: [],
        advisories: [{ id: 'CVE-2099-1001', severe: true, fixedIn: null, in: ['busybox 1.36.1-r29 (no fix yet)'] }],
      },
    })
    const { wrapper } = await render(PackagesView, {}, '/?state=Quarantined')

    await wrapper.findAll('[data-test=version-row] button').find((b) => b.text() === 'How to get it out')!.trigger('click')
    await flushPromises()

    const fix = wrapper.find('[data-test=fix-path]')
    expect(fix.attributes('data-kind')).toBe('NoFixYet')
    expect(fix.find('[data-test=fix-command]').exists()).toBe(false)
    expect(fix.text()).toContain('in busybox 1.36.1-r29 (no fix yet)')
    wrapper.unmount()
  })
})
