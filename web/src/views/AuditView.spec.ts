import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import AuditView from './AuditView.vue'
import type { AuditEntry } from '../api/types'
import { fakeFetch, problem, render } from '../testing/fakeFetch'

const entry = (id: string, type: string, actor: string, summary: string): AuditEntry => ({
  id,
  type,
  source: '/flock/review',
  subject: 'r1',
  actor,
  summary,
  occurredAt: new Date().toISOString(),
  correlationId: 'corr-' + id,
  data: { reason: 'Unmaintained' },
})

const rejected = entry('e1', 'flock.review.tree-rejected.v1', 'Sam Shepherd', 'Sam Shepherd rejected a npm tree: Unmaintained')
const policy = entry('e2', 'flock.review.policy-changed.v1', 'Ari Admin', 'Ari Admin set the review policy auto-approve-green to false.')
const older = entry('e3', 'flock.intake.request-submitted.v1', 'Dana Dev', 'Dana Dev asked for 3 new npm versions for billing-web.')

describe('audit trail', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('lists who did what, newest first, and pages back', async () => {
    fakeFetch({
      'GET /api/v1/insights/audit': { entries: [rejected, policy], next: 1700000000000 },
      'GET /api/v1/insights/audit?before=1700000000000': { entries: [older], next: null },
    })
    const { wrapper } = await render(AuditView)

    const lines = wrapper.findAll('[data-test=entry]')
    expect(lines.map((l) => l.find('[data-test=actor]').text())).toEqual(['Sam Shepherd', 'Ari Admin'])
    await wrapper.find('[data-test=more]').trigger('click')
    await flushPromises()

    expect(wrapper.findAll('[data-test=entry]')).toHaveLength(3)
    expect(wrapper.find('[data-test=more]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('filters by who and what it is about, and opens an entry', async () => {
    const calls = fakeFetch({
      'GET /api/v1/insights/audit': { entries: [rejected, policy], next: null },
      'GET /api/v1/insights/audit?actor=Sam&subject=r1': { entries: [rejected], next: null },
    })
    const { wrapper } = await render(AuditView)

    await wrapper.find('#audit-actor').setValue('Sam')
    await wrapper.find('#audit-subject').setValue('r1')
    await wrapper.find('[data-test=filters]').trigger('submit')
    await flushPromises()

    expect(calls.at(-1)?.url).toBe('/api/v1/insights/audit?actor=Sam&subject=r1')
    expect(wrapper.findAll('[data-test=entry]')).toHaveLength(1)
    await wrapper.find('[data-test=entry] button').trigger('click')
    expect(wrapper.find('[data-test=details]').text()).toContain('corr-e1')
    expect(wrapper.find('[data-test=details]').text()).toContain('Unmaintained')
    wrapper.unmount()
  })

  it('says when the trail is out of reach', async () => {
    fakeFetch({ 'GET /api/v1/insights/audit': problem(403, 'Not allowed') })
    const { wrapper } = await render(AuditView)

    expect(wrapper.find('[data-test=problem]').text()).toContain('Not allowed')
    wrapper.unmount()
  })
})
