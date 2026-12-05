import { afterEach, describe, expect, it, vi } from 'vitest'
import ComparePanel from './ComparePanel.vue'
import type { VersionComparison } from '../api/types'
import { fakeFetch, problem, render } from '../testing/fakeFetch'

const purl = 'pkg:npm/left-pad@1.3.0'

const comparison: VersionComparison = {
  from: { purl: 'pkg:npm/left-pad@1.2.0', fileName: 'left-pad-1.2.0.tgz', integrity: 'sha512-a', approved: true, files: 6, bytes: 4000 },
  to: { purl, fileName: 'left-pad-1.3.0.tgz', integrity: 'sha512-b', approved: false, files: 7, bytes: 5000 },
  unchanged: 2,
  added: [{ path: 'install.js', after: 2048 }],
  removed: [],
  changed: [{ path: 'package.json', before: 600, after: 700 }],
  findings: [{ code: 'install-script-added', path: 'package.json', detail: 'postinstall runs install.js' }],
  addedCount: 1,
  removedCount: 0,
  changedCount: 1,
}

describe('what changed', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('sums up the change and names what is worth a look, never a file’s text', async () => {
    fakeFetch({ [`GET /api/v1/compare?purl=${encodeURIComponent(purl)}`]: comparison })
    const { wrapper } = await render(ComparePanel, { purl })

    expect(wrapper.find('[data-test=compare-summary]').text()).toBe('Since 1.2.0 (in the flock): 1 added, 1 changed, 0 removed, 2 unchanged.')
    expect(wrapper.find('[data-test=compare-findings]').text()).toContain('New install script: runs on install')
    expect(wrapper.find('[data-test=compare-findings]').text()).toContain('postinstall runs install.js')
    expect(wrapper.find('[data-test=compare-files]').text()).toContain('install.js added, 2.0 KB')
    wrapper.unmount()
  })

  it('says why it could not compare', async () => {
    fakeFetch({ [`GET /api/v1/compare?purl=${encodeURIComponent(purl)}`]: problem(422, 'The archive is too large to compare.') })
    const { wrapper } = await render(ComparePanel, { purl })

    expect(wrapper.find('[data-test=compare-problem]').text()).toContain('too large')
    wrapper.unmount()
  })
})
