import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import DecisionPanel from './DecisionPanel.vue'
import { fakeFetch, problem, render } from '../testing/fakeFetch'
import { detail, item, redEvidence } from '../testing/samples'

const id = detail().summary.id

describe('decision panel', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('approves the whole tree with an optional note', async () => {
    const approved = detail({ summary: { ...detail().summary, status: 'Approved' } })
    const calls = fakeFetch({ [`POST /api/v1/review/${id}/approve`]: approved })
    const { wrapper } = await render(DecisionPanel, { request: detail() })

    await wrapper.find('[data-test=approve]').trigger('click')
    await flushPromises()

    expect(calls).toEqual([{ method: 'POST', url: `/api/v1/review/${id}/approve`, body: { reason: null } }])
    expect(wrapper.emitted('decided')).toEqual([[approved]])
    wrapper.unmount()
  })

  it('needs a reason to reject, and sends the alternative', async () => {
    const calls = fakeFetch({ [`POST /api/v1/review/${id}/reject`]: detail() })
    const { wrapper } = await render(DecisionPanel, { request: detail() })

    await wrapper.find('[data-test=reject]').trigger('click')
    expect(wrapper.find('[data-test=problem]').text()).toContain('Say why')
    expect(calls).toEqual([])

    await wrapper.find('#decision-reason').setValue('Unmaintained since 2016.')
    await wrapper.find('#decision-alternative').setValue('pkg:npm/string.prototype.padstart@3.1.6')
    await wrapper.find('[data-test=reject]').trigger('click')
    await flushPromises()

    expect(calls[0]?.body).toEqual({ reason: 'Unmaintained since 2016.', alternative: 'pkg:npm/string.prototype.padstart@3.1.6' })
    wrapper.unmount()
  })

  it('refuses an alternative that is not an exact package URL', async () => {
    const calls = fakeFetch({})
    const { wrapper } = await render(DecisionPanel, { request: detail() })

    await wrapper.find('#decision-reason').setValue('No.')
    await wrapper.find('#decision-alternative').setValue('dayjs')
    await wrapper.find('[data-test=reject]').trigger('click')

    expect(wrapper.find('[data-test=problem]').text()).toContain('package URL with a version')
    expect(calls).toEqual([])
    wrapper.unmount()
  })

  it("can't approve a tree with a blocked version", async () => {
    const blocked = detail({}, [item('left-pad', '1.3.0', 'New'), item('event-stream', '3.3.6', 'Quarantined')])
    fakeFetch({})
    const { wrapper } = await render(DecisionPanel, { request: blocked })

    expect(wrapper.find('[data-test=approve]').attributes('disabled')).toBeDefined()
    expect(wrapper.find('[data-test=blocked]').text()).toContain("can't be approved")
    wrapper.unmount()
  })

  it('keeps the requester from deciding on their own request', async () => {
    fakeFetch({})
    const { wrapper } = await render(DecisionPanel, { request: detail(), ownRequest: true })

    expect(wrapper.find('[data-test=approve]').attributes('disabled')).toBeDefined()
    expect(wrapper.find('[data-test=reject]').attributes('disabled')).toBeDefined()
    expect(wrapper.text()).toContain('another reviewer has to decide')
    wrapper.unmount()
  })

  it('shows why the server refused', async () => {
    fakeFetch({ [`POST /api/v1/review/${id}/approve`]: problem(409, 'Decision not recorded', 'The tree changed upstream.') })
    const { wrapper } = await render(DecisionPanel, { request: detail() })

    await wrapper.find('[data-test=approve]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test=problem]').text()).toContain('The tree changed upstream.')
    expect(wrapper.emitted('decided')).toBeUndefined()
    wrapper.unmount()
  })

  it("won't approve a red tree: a cyber lead has to assess it first", async () => {
    fakeFetch({})
    const request = detail({}, [item('left-pad', '1.1.3', 'New', { evidence: redEvidence() })])
    const { wrapper } = await render(DecisionPanel, { request })

    expect(wrapper.find('[data-test=needs-assessment]').text()).toContain('cyber lead')
    expect(wrapper.find('[data-test=approve]').attributes('disabled')).toBeDefined()
    wrapper.unmount()
  })
})
