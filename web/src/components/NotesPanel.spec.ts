import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import NotesPanel from './NotesPanel.vue'
import type { Note, UserProfile } from '../api/types'
import { useAuth } from '../auth/useAuth'
import { fakeFetch, render } from '../testing/fakeFetch'

const person = (permissions: UserProfile['permissions']): UserProfile => ({ id: 'u1', displayName: 'Dev', provider: 'keycloak', roles: ['flock.developer'], permissions, warnings: [] })

const agentNote: Note = {
  id: 'n1',
  requestId: 'r1',
  text: 'No install scripts.\n<script>alert(1)</script>',
  evidence: ['install-scripts'],
  authorId: 'keycloak:dev',
  authorName: 'Dana',
  agent: true,
  agentName: 'flock agent',
  createdAt: new Date().toISOString(),
}

describe('notes', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    useAuth().profile.value = null
  })

  it("labels an agent's note and shows it as plain text, never HTML", async () => {
    fakeFetch({ 'GET /api/v1/notes?request=r1': [agentNote] })
    const { wrapper } = await render(NotesPanel, { requestId: 'r1' })

    const note = wrapper.find('[data-test=note]')
    expect(note.find('[data-test=agent-label]').exists()).toBe(true)
    expect(note.find('[data-test=note-author]').text()).toBe('flock agent, for Dana')
    expect(note.find('[data-test=note-text]').text()).toContain('<script>alert(1)</script>')
    expect(note.find('script').exists()).toBe(false)
    wrapper.unmount()
  })

  it('lets someone who may add notes add one to a version', async () => {
    useAuth().profile.value = person(['flock.read', 'flock.note'])
    let listed: Note[] = []
    const calls = fakeFetch({
      'GET /api/v1/notes?purl=pkg%3Anpm%2Fleft-pad%401.3.0': () => listed,
      'POST /api/v1/notes': () => {
        listed = [{ ...agentNote, agent: false, agentName: null, purl: 'pkg:npm/left-pad@1.3.0', requestId: null, text: 'Checked.' }]
        return listed[0]
      },
    })
    const { wrapper } = await render(NotesPanel, { purl: 'pkg:npm/left-pad@1.3.0' })
    expect(wrapper.find('[data-test=no-notes]').exists()).toBe(true)

    await wrapper.find('#note-text').setValue('Checked.')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ purl: 'pkg:npm/left-pad@1.3.0', text: 'Checked.' })
    expect(wrapper.find('[data-test=note-author]').text()).toBe('Dana')
    wrapper.unmount()
  })

  it('offers no form to someone who only reads', async () => {
    useAuth().profile.value = person(['flock.read'])
    fakeFetch({ 'GET /api/v1/notes?request=r1': [] })
    const { wrapper } = await render(NotesPanel, { requestId: 'r1' })

    expect(wrapper.find('form').exists()).toBe(false)
    wrapper.unmount()
  })
})
